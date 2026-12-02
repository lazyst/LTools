using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using LTools.Core.Actions;

namespace LTools.Features.UserUi;

/// <summary>
/// 给 XAML 绑定用的动态对象：键集合来自动作状态，支持 <c>{Binding 名字}</c> 与双向写回。
/// </summary>
/// <remarks>
/// <para>
/// WPF 的数据绑定不认识 <see cref="Dictionary{TKey,TValue}"/> 的键，也不认识 <c>Value</c>；
/// 这里用 <see cref="ICustomTypeDescriptor"/> 把「键 → 属性」暴露给绑定引擎，
/// 用 <see cref="INotifyPropertyChanged"/> 通知更新。子动作输出新键时整表刷新一次。
/// </para>
/// <para>
/// 只做「可绑定」这一件事；<see cref="Value"/> 的转换在 <see cref="UiValueMap"/>。
/// </para>
/// </remarks>
internal sealed class UiObject : ICustomTypeDescriptor, INotifyPropertyChanged
{
    private readonly Dictionary<string, object?> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private PropertyDescriptorCollection? _properties;

    public UiObject()
    {
    }

    public UiObject(IReadOnlyDictionary<string, Value> values)
    {
        foreach (KeyValuePair<string, Value> pair in values)
            Set(pair.Key, UiValueMap.ToClr(pair.Value));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>当前全部键（按插入顺序，大小写不敏感）。</summary>
    public IReadOnlyList<string> Keys => _names.Values.ToList();

    public object? Get(string name)
    {
        name = (name ?? "").Trim();
        return _values.TryGetValue(name, out object? value) ? value : null;
    }

    public void Set(string name, object? value)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return;

        if (!_values.TryGetValue(name, out object? current) || !SameValue(current, value))
        {
            _values[name] = value;
            _names[name] = name;
            _properties = null;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
        else if (!_names.ContainsKey(name))
        {
            _names[name] = name;
            _properties = null;
        }
    }

    /// <summary>把一份状态合并进来（<c>ui.window.patch</c>）；没出现的键保持原值。</summary>
    public void Merge(IReadOnlyDictionary<string, Value> values)
    {
        foreach (KeyValuePair<string, Value> pair in values)
            Set(pair.Key, UiValueMap.ToClr(pair.Value));
    }

    /// <summary>取当前状态的快照（事件发给执行器用）。</summary>
    public Dictionary<string, Value> Snapshot()
    {
        var result = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, object?> pair in _values)
            result[pair.Key] = UiValueMap.ToValue(pair.Value);
        return result;
    }

    public Value ToValue() =>
        Value.FromObject(_values.Select(pair =>
            new KeyValuePair<string, Value>(pair.Key, UiValueMap.ToValue(pair.Value))));

    private static bool SameValue(object? a, object? b) =>
        ReferenceEquals(a, b)
        || (a == null ? b == null : b != null && a.Equals(b));

    // ============ ICustomTypeDescriptor ============

    public AttributeCollection GetAttributes() => AttributeCollection.Empty;

    public string? GetClassName() => null;

    public string? GetComponentName() => null;

    public TypeConverter? GetConverter() => null;

    public PropertyDescriptor? GetDefaultProperty() => null;

    public object? GetEditor(Type editorBaseType) => null;

    public EventDescriptor? GetDefaultEvent() => null;

    public EventDescriptorCollection GetEvents() => EventDescriptorCollection.Empty;

    public EventDescriptorCollection GetEvents(Attribute[]? attributes) => EventDescriptorCollection.Empty;

    public object GetPropertyOwner(PropertyDescriptor? pd) => this;

    public PropertyDescriptorCollection GetProperties() =>
        _properties ??= BuildProperties();

    public PropertyDescriptorCollection GetProperties(Attribute[]? attributes) => GetProperties();

    private PropertyDescriptorCollection BuildProperties()
    {
        var list = new List<PropertyDescriptor>(_names.Count);
        foreach (string name in _names.Values)
            list.Add(new UiPropertyDescriptor(this, name, _values.TryGetValue(name, out object? value)
                ? value?.GetType() ?? typeof(object)
                : typeof(object)));
        return new PropertyDescriptorCollection(list.ToArray());
    }

    private sealed class UiPropertyDescriptor : PropertyDescriptor
    {
        private readonly UiObject _owner;
        private readonly Type _type;

        public UiPropertyDescriptor(UiObject owner, string name, Type type)
            : base(name, null)
        {
            _owner = owner;
            _type = type;
        }

        public override Type ComponentType => typeof(UiObject);

        public override bool IsReadOnly => false;

        public override Type PropertyType => _type;

        public override bool CanResetValue(object component) => false;

        public override object? GetValue(object? component) => _owner.Get(Name);

        public override void SetValue(object? component, object? value) => _owner.Set(Name, value);

        public override void ResetValue(object component) { }

        public override bool ShouldSerializeValue(object component) => false;
    }
}

/// <summary>可绑定、可通知的列表：<c>ItemsSource="{Binding 图片}"</c> 用它。</summary>
internal sealed class UiList : ObservableCollection<object?>
{
    public UiList()
    {
    }

    public UiList(IEnumerable<object?> items) : base(items)
    {
    }

    public Value ToValue() =>
        Value.FromList(this.Select(UiValueMap.ToValue));

    /// <summary>监听元素变化（嵌套对象改了属性时把整表再读一遍）。</summary>
    public void Listen(Action changed)
    {
        CollectionChanged += (_, _) => changed();
    }
}

/// <summary><see cref="Value"/> 与 WPF 绑定对象之间的唯一转换处。</summary>
internal static class UiValueMap
{
    public static object? ToClr(Value? value)
    {
        if (value == null) return null;

        return value.Kind switch
        {
            ValueKind.text => value.AsText(),
            ValueKind.number => value.NumberValue,
            ValueKind.@bool => value.BoolValue,
            ValueKind.list => new UiList(value.Items.Select(ToClr)),
            ValueKind.@object => new UiObject(value.Members),
            _ => value.AsText(),
        };
    }

    public static Value ToValue(object? value)
    {
        switch (value)
        {
            case null:
                return Value.Empty;
            case Value existing:
                return existing;
            case UiObject obj:
                return obj.ToValue();
            case UiList list:
                return list.ToValue();
            case string text:
                return Value.FromText(text);
            case bool flag:
                return Value.FromBool(flag);
            case byte or sbyte or short or ushort or int or uint or long or ulong
                or float or double or decimal:
                return Value.FromNumber(Convert.ToDouble(value, CultureInfo.InvariantCulture));
            case IReadOnlyDictionary<string, Value> map:
                return Value.FromObject(map.Select(pair =>
                    new KeyValuePair<string, Value>(pair.Key, pair.Value)));
            case IDictionary<string, object?> map:
                return Value.FromObject(map.Select(pair =>
                    new KeyValuePair<string, Value>(pair.Key, ToValue(pair.Value))));
            case System.Collections.IEnumerable items:
                return Value.FromList(items.Cast<object?>().Select(ToValue));
            default:
                return Value.FromText(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
        }
    }

    /// <summary>从一份值对象构造根状态（用于窗口 <c>DataContext</c>）。</summary>
    public static UiObject NewRoot(IReadOnlyDictionary<string, Value> state) => new(state);

    /// <summary>把字符串按最像的类型放进状态（<c>set:</c> 用）。</summary>
    public static Value InferText(string text)
    {
        text ??= "";
        if (text.Equals("true", StringComparison.OrdinalIgnoreCase)) return Value.FromBool(true);
        if (text.Equals("false", StringComparison.OrdinalIgnoreCase)) return Value.FromBool(false);
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
            return Value.FromNumber(number);
        return Value.FromText(text);
    }
}
