using Windows.System.Display;

namespace Vela.App;

/// <summary>UI 线程上的成对屏幕保持请求；不改变系统电源设置，也不阻止用户主动锁屏。</summary>
internal sealed class PlaybackDisplayRequest
{
    private DisplayRequest? _request;
    private bool _active;
    private bool _activationFailed;

    /// <summary>只在状态变化时调用系统。激活失败后本窗口不重试；释放失败保留计数供后续关闭重试。</summary>
    public Exception? Update(bool active)
    {
        if (_active == active || active && _activationFailed) return null;
        try
        {
            if (active) (_request ??= new DisplayRequest()).RequestActive();
            else _request!.RequestRelease();
            _active = active;
            return null;
        }
        catch (Exception error)
        {
            if (active) _activationFailed = true;
            return error;
        }
    }
}
