using LTools.Core.Actions;

namespace LTools.Features.Units.Data;

/// <summary>
/// 加解密模块（单段模块名 <c>crypto</c>）：AES / DES / RSA 加密与解密。
/// </summary>
public sealed class CryptoModuleUnit : IStepUnit
{
    private static readonly ActionErrorKind[] Failures =
    {
        ActionErrorKind.unknown, ActionErrorKind.precondition,
    };

    private static readonly Dictionary<string, string> AlgorithmLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["aes"] = "AES",
        ["des"] = "DES",
        ["rsa"] = "RSA（PEM 密钥）",
    };

    private static readonly Dictionary<string, string> EncodingLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["utf8"] = "UTF-8 文本",
        ["hex"] = "十六进制",
        ["base64"] = "Base64",
    };

    private static string Ex(string op, string text) =>
        $"{{\"name\":\"{op}\",\"steps\":[{{\"unit\":\"crypto\",\"in\":{{\"operation\":\"{op}\",\"text\":{text},\"algorithm\":\"aes\",\"key\":\"0123456789abcdef\",\"iv\":\"abcdef0123456789\"}}}}]}}";

    public UnitSpec Spec { get; } = new()
    {
        Key = "crypto",
        Name = "加解密",
        Category = "文本与数据",
        Icon = "script",
        Description = "AES / DES / RSA 加密与解密文本；对称算法需密钥与初始向量，RSA 的密钥填 PEM 文本",
        Kind = UnitKind.pure,
        DefaultOperation = "encrypt",
        Operations = new[]
        {
            new OperationSpec(
                "encrypt", "加密", new[] { "text", "algorithm", "key", "iv", "keyEncoding" },
                new[] { "text", "hex", "found" }, UnitKind.pure, RequiresHuman: false,
                Failures, Probeable: true, new[] { "加密", "encrypt", "AES" },
                "AES / DES / RSA 加密文本；输出 Base64 密文与十六进制密文",
                Ex("encrypt", "\"hello\"")),
            new OperationSpec(
                "decrypt", "解密", new[] { "text", "algorithm", "key", "iv", "keyEncoding" },
                new[] { "text", "found" }, UnitKind.pure, RequiresHuman: false,
                Failures, Probeable: true, new[] { "解密", "decrypt", "AES" },
                "AES / DES / RSA 解密 Base64 密文，输出明文",
                Ex("decrypt", "\"aGVsbG8=\"")),
        },
        Inputs = new[]
        {
            new InputSpec("text", "输入文本", ValueKind.text, InputEditor.multiline, Required: true,
                Description: "加密时是明文，解密时是 Base64 密文；可写 ${变量}"),
            new InputSpec("algorithm", "算法", ValueKind.text, InputEditor.enumList,
                Required: true, Default: Value.FromText("aes"),
                Options: CryptoAlgorithms.Algorithms, Labels: AlgorithmLabels,
                Description: "AES / DES 为对称加密（需初始向量）；RSA 的「密钥」直接填 PEM 文本"),
            new InputSpec("key", "密钥", ValueKind.text, Required: true,
                Description: "AES：16/24/32 字节；DES：8 字节；RSA：PEM 公钥（加密）或私钥（解密）文本"),
            new InputSpec("iv", "初始向量", ValueKind.text, Required: true,
                VisibleWhen: "algorithm in ('aes','des')",
                Description: "AES 16 字节 / DES 8 字节；按「密钥格式」解码。RSA 不需要"),
            new InputSpec("keyEncoding", "密钥格式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("utf8"), Options: CryptoAlgorithms.KeyEncodings,
                Labels: EncodingLabels, Advanced: true,
                Description: "utf8 = 直接按文本取字节；hex / base64 给精确字节"),
        },
        Outputs = new[]
        {
            new OutputSpec("text", "结果文本", ValueKind.text, "text",
                Description: "加密后的 Base64 密文或解密后的明文"),
            new OutputSpec("hex", "十六进制", ValueKind.text,
                Description: "小写十六进制密文（仅加密输出）"),
            new OutputSpec("found", "成功", ValueKind.@bool,
                Description: "成功即真；失败整步报错，不会留假"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string op = args.Text("operation").Trim().ToLowerInvariant();
        switch (op)
        {
            case "encrypt":
            {
                byte[] cipher = CryptoAlgorithms.Encrypt(
                    args.Text("text"),
                    args.Text("algorithm").Trim().ToLowerInvariant(),
                    args.Text("key"),
                    args.Text("iv"),
                    args.Text("keyEncoding").Trim().ToLowerInvariant());
                ctx.SetOutput("text", Value.FromText(Convert.ToBase64String(cipher)));
                ctx.SetOutput("hex", Value.FromText(Convert.ToHexString(cipher).ToLowerInvariant()));
                ctx.SetOutput("found", Value.FromBool(true));
                break;
            }
            case "decrypt":
            {
                ctx.SetOutput("text", Value.FromText(""));
                ctx.SetOutput("found", Value.FromBool(false));
                string plain = CryptoAlgorithms.Decrypt(
                    args.Text("text"),
                    args.Text("algorithm").Trim().ToLowerInvariant(),
                    args.Text("key"),
                    args.Text("iv"),
                    args.Text("keyEncoding").Trim().ToLowerInvariant());
                ctx.SetOutput("text", Value.FromText(plain));
                ctx.SetOutput("found", Value.FromBool(true));
                break;
            }
            default:
                throw new ActionException($"未知加解密操作：{op}");
        }
    }
}
