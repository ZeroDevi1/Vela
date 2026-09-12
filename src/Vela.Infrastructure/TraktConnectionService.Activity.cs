using Vela.Domain;

namespace Vela.Infrastructure;

public sealed partial class TraktConnectionService
{
    /// <summary>读取经过验证的本人活动，数据端点 401 最多重试一次；退出/切换令牌后不返回旧会话结果。</summary>
    public async Task<TraktActivityPage> GetActivityAsync(TraktActivityKind kind, int page, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _coordinator.Capture()); token = linked.Token;
        var state = await ValidateAsync(token);
        TraktActivityPage result;
        using (var client = _client(state.Credentials!))
        {
            try { result = await client.GetActivityAsync(state.Tokens!, kind, page, token); }
            catch (TraktHttpException error) when (error.Status == 401)
            {
                var current = await _store.LoadAsync(token);
                if (!current.LoggedIn || current.User?.Subject != state.User?.Subject) throw new OperationCanceledException("Trakt 会话已变化。");
                state = current.Tokens!.AccessToken != state.Tokens!.AccessToken ? current : await ValidateAsync(token, forceRefresh: true);
                using var retried = _client(state.Credentials!); result = await retried.GetActivityAsync(state.Tokens!, kind, page, token);
            }
        }
        var final = await _store.LoadAsync(token); token.ThrowIfCancellationRequested();
        if (!final.LoggedIn || final.User?.Subject != state.User?.Subject || final.Tokens!.AccessToken != state.Tokens!.AccessToken)
            throw new OperationCanceledException("Trakt 会话已变化。");
        return result;
    }
}
