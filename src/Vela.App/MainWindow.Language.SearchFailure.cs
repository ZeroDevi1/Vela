using Vela.Domain;

namespace Vela.App;

public sealed partial class MainWindow
{
    private static readonly string[] SearchFailureLanguageKeys = Enum.GetValues<SearchFailureKind>()
        .Select(kind => "SearchFailure" + kind).ToArray();

    // Error 仍决定失败状态；无分类的旧结果保留原文，不能变成成功或猜测错误类型。
    private string? LocalizeSearchFailure(string? error, SearchFailure? failure)
    {
        if (error is null || failure is null || !Enum.IsDefined(failure.Kind)) return error;
        var key = "SearchFailure" + failure.Kind;
        return failure.Kind switch
        {
            SearchFailureKind.Http => failure.HttpStatus is { } status
                ? FormatInterfaceText(key, "请求失败（HTTP {0}）", status) : error,
            SearchFailureKind.Unknown => failure.ExceptionType is { } type
                ? FormatInterfaceText(key, "来源读取失败（{0}）", type) : error,
            _ => InterfaceText(key, error)
        };
    }
}
