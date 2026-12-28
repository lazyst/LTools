using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Markup;
using System.Xml;

namespace LTools.Features.UserUi;

/// <summary>
/// 用户 XAML 的进门检查与加载。
/// </summary>
/// <remarks>
/// <para>
/// 只放行 WPF 自带类型 + <c>LTools</c> / <c>LTools.UiKit</c>（程序集 <c>LTools.Ui</c>）：根必须是 <c>Window</c>，
/// 不许 <c>x:Class</c> / <c>x:Code</c> / <c>x:Static</c> / 任意 <c>clr-namespace</c>，
/// 页面里的对象在加载后再按程序集校验一遍。解析失败把行号带回去，别只说「XAML 有错」。
/// </para>
/// <para>
/// 主题资源在解析前挂到 <c>Window.Resources</c>，所以用户可以直接写
/// <c>{StaticResource BgBrush}</c> 这类宿主主题里的名字。
/// </para>
/// </remarks>
internal static class UiXamlLoader
{
    private const string PresentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const string XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string UserUiNs = "clr-namespace:LTools.Features.UserUi;assembly=LTools";

    /// <summary>允许从 XAML 实例化的程序集（其余一律拒绝）。</summary>
    private static readonly HashSet<string> AllowedAssemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "PresentationFramework",
        "PresentationCore",
        "WindowsBase",
        "System.Xaml",
        "System.Private.CoreLib",
        "System.Runtime",
        "System.ObjectModel",
        "mscorlib",
        "LTools",
        "LTools.Ui",
    };

    /// <summary>x: 命名空间里允许出现的指令（其余会绕过对象模型，直接拒绝）。</summary>
    private static readonly HashSet<string> AllowedXamlDirectives = new(StringComparer.OrdinalIgnoreCase)
    {
        "Name", "Key", "Type", "Null", "Array", "Uid", "Shared", "ClassModifier",
    };

    private static readonly HashSet<string> BannedElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "ObjectDataProvider", "XmlDataProvider", "Code",
        "WebBrowser", "Frame", "MediaElement", "Hyperlink",
    };

    /// <summary>允许出现在 URI 属性里的本地盘符路径（不做网络 / 文件 URI 解释）。</summary>
    private static readonly Regex SchemePattern = new(@"^\s*([A-Za-z][A-Za-z0-9+.-]*):", RegexOptions.CultureInvariant);

    /// <summary>可能触发资源加载 / 导航的 URI 属性；这些属性上的字面远程地址一律拒绝。</summary>
    private static readonly HashSet<string> UriAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Source", "ImageSource", "UriSource", "NavigateUri", "BaseUri", "Uri", "Href", "StreamSource",
    };

    /// <summary>单份 XAML 的大小上限（UTF-8 字节）。</summary>
    public const int MaxXamlBytes = 512 * 1024;

    private const string MaxXamlSizeText = "512 KB";

    /// <summary>
    /// 加载成 <see cref="Window"/>；失败返回 null 并写 <paramref name="error"/>（带行号）。
    /// </summary>
    public static Window? Load(string xaml, out string? error)
    {
        error = null;
        string? cleaned = Sanitize(xaml, out error);
        if (cleaned == null) return null;

        try
        {
            object root = XamlReader.Parse(cleaned);
            if (root is not Window window)
            {
                error = "根节点必须是 Window。";
                return null;
            }

            if (CheckTree(window) is { } problem)
            {
                try { window.Close(); } catch { /* 还没显示 */ }
                error = problem;
                return null;
            }

            return window;
        }
        catch (Exception ex)
        {
            error = Describe(ex);
            return null;
        }
    }

    /// <summary>
    /// 净化 + 注入主题资源；失败返回 null。返回的字符串可以直接交给 <see cref="XamlReader"/>。
    /// </summary>
    /// <param name="source">出错时说明 XAML 来源（内联 / 文件路径）。</param>
    public static string? Sanitize(string xaml, out string? error, string? source = null)
    {
        error = null;
        xaml ??= "";
        if (xaml.Trim().Length == 0)
        {
            error = "XAML 是空的。";
            return null;
        }

        int bytes = System.Text.Encoding.UTF8.GetByteCount(xaml);
        if (bytes > MaxXamlBytes)
        {
            error = $"XAML 超过 {MaxXamlSizeText} 大小上限（{MaxXamlBytes:N0} 字节），当前 {bytes:N0} 字节；"
                + $"来源：{source ?? "内联 XAML"}。请精简界面，大段文本放到变量 / 文件里。";
            return null;
        }

        XmlDocument document;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = false,
            };
            using var reader = XmlReader.Create(new System.IO.StringReader(xaml), settings);
            document = new XmlDocument { XmlResolver = null, PreserveWhitespace = true };
            document.Load(reader);
        }
        catch (XmlException ex)
        {
            error = $"XAML 不是合法 XML（第 {ex.LineNumber} 行，第 {ex.LinePosition} 列）：{ex.Message}";
            return null;
        }

        XmlElement? root = document.DocumentElement;
        if (root == null || root.LocalName != "Window" || root.NamespaceURI != PresentationNs)
        {
            error = "根节点必须是 <Window>（xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"）。";
            return null;
        }

        if (Inspect(root) is { } problem)
        {
            error = problem;
            return null;
        }

        InjectTheme(root);
        return document.OuterXml;
    }

    /// <summary>XAML 里引用到的状态键（<c>{Binding 名字}</c> 与 <c>set:名字=</c>）。</summary>
    public static IReadOnlyList<string> ReferencedKeys(string xaml)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in Regex.Matches(xaml ?? "", @"\{\s*Binding\s+(?:Path\s*=\s*)?([^\s,}=]+)"))
            keys.Add(match.Groups[1].Value);

        foreach (Match match in Regex.Matches(xaml ?? "", @"set:([A-Za-z_][\w]*)\s*="))
            keys.Add(match.Groups[1].Value);

        return keys.ToList();
    }

    /// <summary>XAML 里声明的事件 DSL（<c>lt:Att.Action</c>），按出现顺序。</summary>
    public static IReadOnlyList<string> ActionReferences(string xaml)
    {
        var actions = new List<string>();
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            };
            using var reader = XmlReader.Create(new System.IO.StringReader(xaml ?? ""), settings);
            var document = new XmlDocument { XmlResolver = null };
            document.Load(reader);

            foreach (XmlNode node in document.GetElementsByTagName("*"))
            {
                if (node is not XmlElement element) continue;

                foreach (XmlAttribute attribute in element.Attributes)
                {
                    // XAML 里的附加属性是 「Att.Action」 这个整体当属性名；
                    // 手写 <lt:Att.Action> 元素时才会出现单独的 Action 节点。
                    if (attribute.LocalName is not ("Att.Action" or "Action")) continue;
                    if (!IsUserUiNamespace(attribute.NamespaceURI)) continue;
                    if (attribute.Value.Trim().Length > 0) actions.Add(attribute.Value);
                }
            }
        }
        catch
        {
            // 语法错误由 Sanitize / Load 报；这里只是给编辑器做引用检查。
        }

        return actions;
    }

    /// <summary>写了 <c>lt:Att.Placeholder</c> 但不是 <c>TextBox</c> 的元素名（运行期忽略，校验期给 warning）。</summary>
    public static IReadOnlyList<string> MisplacedPlaceholders(string xaml)
    {
        var elements = new List<string>();
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            };
            using var reader = XmlReader.Create(new System.IO.StringReader(xaml ?? ""), settings);
            var document = new XmlDocument { XmlResolver = null };
            document.Load(reader);

            foreach (XmlNode node in document.GetElementsByTagName("*"))
            {
                if (node is not XmlElement element || element.LocalName == "TextBox") continue;

                foreach (XmlAttribute attribute in element.Attributes)
                {
                    bool isPlaceholder = attribute.LocalName is "Att.Placeholder" or "Placeholder";
                    if (isPlaceholder && IsUserUiNamespace(attribute.NamespaceURI))
                    {
                        elements.Add(element.LocalName);
                        break;
                    }
                }
            }
        }
        catch
        {
            // 语法错误由 Sanitize / Load 报；这里只是给编辑器做提示。
        }

        return elements;
    }

    // ============ 检查 ============

    private static string? Inspect(XmlElement element)
    {
        string ns = element.NamespaceURI;
        if (!AllowedElementNamespace(ns))
            return $"不允许从 XAML 引用命名空间「{ns}」（只能用 WPF 控件或 LTools.Features.UserUi）。";

        if (BannedElements.Contains(element.LocalName))
        {
            return element.LocalName switch
            {
                "WebBrowser" or "Frame" => $"XAML 里不允许使用 <{element.LocalName}>：不能加载外部页面或导航。",
                "MediaElement" => "XAML 里不允许使用 <MediaElement>：不支持媒体播放。",
                "Hyperlink" => "XAML 里不允许使用 <Hyperlink>：无法拦截导航，需要链接请用按钮事件交给子动作。",
                _ => $"XAML 里不允许使用 <{element.LocalName}>。",
            };
        }

        foreach (XmlAttribute attribute in element.Attributes)
        {
            string an = attribute.NamespaceURI;

            if (ValueUsesBannedExtension(element, attribute.Value) is { } banned)
                return $"XAML 里不允许使用 {banned}。";

            // 资源字典只能从随包分发的主题加载：任意程序集的 BAML 等于把别人的代码带进来。
            if (element.LocalName == "ResourceDictionary"
                && attribute.LocalName == "Source"
                && !IsAllowedResourceSource(attribute.Value))
            {
                return $"XAML 里不允许加载外部资源字典：{attribute.Value}";
            }

            // 没有命名空间的普通属性（Width / Content / Click…）交给 WPF 自己的解析器。
            if (an.Length == 0 || attribute.Name == "xmlns" || an == "http://www.w3.org/2000/xmlns/")
            {
                if (UriAttributes.Contains(attribute.LocalName)
                    && !(element.LocalName == "ResourceDictionary" && attribute.LocalName == "Source")
                    && IsDisallowedUri(attribute.Value))
                {
                    return $"XAML 里不允许在 {attribute.LocalName} 上使用远程 / 文件 URI：{attribute.Value}";
                }

                continue;
            }

            if (an == XamlNs)
            {
                if (!AllowedXamlDirectives.Contains(attribute.LocalName))
                    return $"XAML 里不允许使用 x:{attribute.LocalName}。";
                continue;
            }

            // 附加属性（lt:Att.Action）来自允许的 clr-namespace；其余一律拒绝。
            if (!AllowedElementNamespace(an))
                return $"XAML 里不允许使用属性「{attribute.Name}」的命名空间。";
        }

        foreach (XmlNode child in element.ChildNodes)
        {
            if (child is not XmlElement childElement) continue;
            if (Inspect(childElement) is { } problem) return problem;
        }

        return null;
    }

    /// <summary>
    /// 属性值里的标记扩展：<c>{x:Static ...}</c> 这类可以绕过元素类型检查，
    /// 在解析阶段就读任意静态成员 / 反射信息，所以按名字直接拒绝。
    /// </summary>
    private static string? ValueUsesBannedExtension(XmlElement element, string? value)
    {
        if (string.IsNullOrEmpty(value) || value.IndexOf('{') < 0) return null;

        var banned = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Static", "Code", "Reference", "FactoryMethod", "Arguments",
        };

        foreach (Match match in Regex.Matches(value, @"\{\s*([A-Za-z_][\w.-]*):([A-Za-z_][\w.-]*)"))
        {
            string prefix = match.Groups[1].Value;
            string name = match.Groups[2].Value;

            string ns;
            try { ns = element.GetNamespaceOfPrefix(prefix) ?? ""; }
            catch { ns = ""; }

            if (ns == XamlNs && banned.Contains(name))
                return prefix + ":" + name;

            if (ns.Length > 0 && ns != PresentationNs && ns != XamlNs && !AllowedElementNamespace(ns))
                return prefix + ":" + name;
        }

        return null;
    }

    private static bool IsAllowedResourceSource(string? source)
    {
        source = (source ?? "").Trim();
        return source.Length == 0
            || source.StartsWith("pack://application:,,,/LTools;", StringComparison.OrdinalIgnoreCase)
            || source.StartsWith("pack://application:,,,/LTools.Ui;", StringComparison.OrdinalIgnoreCase)
            || source.StartsWith("/LTools;component/", StringComparison.OrdinalIgnoreCase)
            || source.StartsWith("/LTools.Ui;component/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 字面 URI 只允许本地盘符路径与相对路径；远程 scheme、file:、pack:、UNC / 协议相对地址拒绝。
    /// 绑定表达式（<c>{Binding ...}</c>）交给运行期数据，不在这里按字符串判断。
    /// </summary>
    private static bool IsDisallowedUri(string? raw)
    {
        string value = (raw ?? "").Trim();
        if (value.Length == 0 || value.StartsWith('{')) return false;
        if (value.StartsWith("//", StringComparison.Ordinal)
            || value.StartsWith(@"\\", StringComparison.Ordinal))
            return true;

        Match match = SchemePattern.Match(value);
        if (!match.Success) return false;

        string scheme = match.Groups[1].Value;
        // C:\dir\a.png 这种单字母盘符路径不是 URI。
        if (scheme.Length == 1 && value.Length > 2 && (value[2] == '\\' || value[2] == '/')) return false;
        return true;
    }

    private static bool IsUserUiNamespace(string ns) =>
        string.Equals(ns, UserUiNs, StringComparison.OrdinalIgnoreCase)
        || string.Equals(ns, "clr-namespace:LTools.Features.UserUi", StringComparison.OrdinalIgnoreCase);

    private static bool AllowedElementNamespace(string ns) =>
        ns.Length == 0
        || ns == PresentationNs
        || ns == XamlNs
        || string.Equals(ns, UserUiNs, StringComparison.OrdinalIgnoreCase)
        || string.Equals(ns, "clr-namespace:LTools.Features.UserUi", StringComparison.OrdinalIgnoreCase)
        || string.Equals(ns, "clr-namespace:LTools.UiKit;assembly=LTools.Ui", StringComparison.OrdinalIgnoreCase)
        || string.Equals(ns, "clr-namespace:LTools.UiKit", StringComparison.OrdinalIgnoreCase);

    private static string? CheckTree(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            DependencyObject current = stack.Pop();
            string assembly = current.GetType().Assembly.GetName().Name ?? "";
            if (!AllowedAssemblies.Contains(assembly))
                return $"XAML 里不允许使用类型「{current.GetType().FullName}」（来自 {assembly}）。";

            System.Collections.IEnumerable children;
            try { children = LogicalTreeHelper.GetChildren(current); }
            catch { continue; }

            foreach (object? child in children)
                if (child is DependencyObject dependencyObject)
                    stack.Push(dependencyObject);
        }

        return null;
    }

    // ============ 主题资源 ============

    private const string ModernThemeSource = "pack://application:,,,/LTools;component/Themes/Modern.xaml";
    private const string UiThemeSource = "pack://application:,,,/LTools.Ui;component/Themes/Ui.xaml";

    /// <summary>
    /// 把用户 <c>Window.Resources</c> 规整成一个显式 <c>ResourceDictionary</c>：
    /// 直接写的 <c>Style</c> / <c>DataTemplate</c> / 转换器（隐式字典）包进字典，
    /// 主题源放在 <c>MergedDictionaries</c> 最前（用户 <c>StaticResource</c> 在解析时就能找到），
    /// 用户已有的合并字典原样保留，已手动合并的主题不重复追加。
    /// </summary>
    private static void InjectTheme(XmlElement root)
    {
        XmlDocument document = root.OwnerDocument!;

        XmlElement resources = FindDirectChild(root, "Window.Resources")
            ?? Create(document, "Window.Resources");
        if (resources.ParentNode == null)
            root.PrependChild(resources);

        XmlElement dictionary = NormalizeResources(document, resources);

        XmlElement? merged = dictionary.ChildNodes.OfType<XmlElement>()
            .FirstOrDefault(e => e.LocalName == "ResourceDictionary.MergedDictionaries"
                                 && e.NamespaceURI == PresentationNs);
        if (merged == null)
        {
            merged = Create(document, "ResourceDictionary.MergedDictionaries");
            dictionary.PrependChild(merged);
        }
        else if (!ReferenceEquals(dictionary.FirstChild, merged))
        {
            dictionary.RemoveChild(merged);
            dictionary.PrependChild(merged);
        }

        // 收集已有合并字典（按 Source 去重主题项），主题排最前后接用户自己的字典。
        var existing = merged.ChildNodes.OfType<XmlElement>()
            .Where(e => e.LocalName == "ResourceDictionary" && e.NamespaceURI == PresentationNs)
            .ToList();
        var other = new List<XmlElement>();
        var theme = new Dictionary<string, XmlElement>(StringComparer.OrdinalIgnoreCase);

        foreach (XmlElement entry in existing)
        {
            string source = entry.GetAttribute("Source").Trim();
            if (IsThemeSource(source, "Modern.xaml"))
                theme.TryAdd(ModernThemeSource, entry);
            else if (IsThemeSource(source, "Ui.xaml"))
                theme.TryAdd(UiThemeSource, entry);
            else
                other.Add(entry);
        }

        foreach (XmlNode node in merged.ChildNodes.Cast<XmlNode>().Where(n => n is XmlElement).ToList())
            merged.RemoveChild(node);

        foreach (string source in new[] { ModernThemeSource, UiThemeSource })
        {
            if (!theme.TryGetValue(source, out XmlElement? entry))
            {
                entry = Create(document, "ResourceDictionary");
                entry.SetAttribute("Source", source);
            }

            merged.AppendChild(entry);
        }

        foreach (XmlElement entry in other)
            merged.AppendChild(entry);
    }

    private static bool IsThemeSource(string source, string fileName) =>
        source.EndsWith("/Themes/" + fileName, StringComparison.OrdinalIgnoreCase);

    /// <summary>把 Window.Resources 的内容统一成单个 ResourceDictionary，返回该字典。</summary>
    private static XmlElement NormalizeResources(XmlDocument document, XmlElement resources)
    {
        var elements = resources.ChildNodes.OfType<XmlElement>().ToList();
        XmlElement? single = elements.Count == 1
            && elements[0].LocalName == "ResourceDictionary"
            && elements[0].NamespaceURI == PresentationNs
                ? elements[0]
                : null;

        if (single != null && !single.HasAttribute("Source"))
            return single;

        if (single != null)
        {
            // <Window.Resources><ResourceDictionary Source="…"/></Window.Resources>：
            // 这个带 Source 的字典只能当合并项，外面再包一层容器。
            resources.RemoveChild(single);
            var container = Create(document, "ResourceDictionary");
            var merged = Create(document, "ResourceDictionary.MergedDictionaries");
            merged.AppendChild(single);
            container.AppendChild(merged);
            resources.AppendChild(container);
            return container;
        }

        if (elements.Count == 0)
        {
            XmlElement empty = Create(document, "ResourceDictionary");
            resources.AppendChild(empty);
            return empty;
        }

        // 隐式资源：直接把 Style / DataTemplate / 转换器 / MergedDictionaries 搬进显式字典。
        var wrapped = Create(document, "ResourceDictionary");
        foreach (XmlNode node in resources.ChildNodes.Cast<XmlNode>().ToList())
        {
            resources.RemoveChild(node);
            if (node is XmlElement element
                && element.LocalName == "ResourceDictionary.MergedDictionaries"
                && element.NamespaceURI == PresentationNs)
            {
                wrapped.AppendChild(element);
                continue;
            }

            if (node is XmlElement || node is XmlComment)
                wrapped.AppendChild(node);
        }

        resources.AppendChild(wrapped);
        return wrapped;
    }

    private static XmlElement? FindDirectChild(XmlElement parent, string localName) =>
        parent.ChildNodes.OfType<XmlElement>()
            .FirstOrDefault(e => e.LocalName == localName && e.NamespaceURI == parent.NamespaceURI);

    private static XmlElement Create(XmlDocument document, string localName) =>
        document.CreateElement(localName, PresentationNs);

    private static string Describe(Exception ex)
    {
        if (ex is XamlParseException parse)
            return $"XAML 解析失败（第 {parse.LineNumber} 行，第 {parse.LinePosition} 列）：{parse.Message}";

        Exception? inner = ex.InnerException;
        return inner == null ? ex.Message : $"{ex.Message}：{inner.Message}";
    }
}
