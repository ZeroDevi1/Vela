namespace Vela.App;

public sealed partial class MainWindow
{
    private bool _openingExternalSearch;
    private CatalogWindow GetCatalogWindow()
    {
        if (_catalogWindow is null)
        {
            var window = new CatalogWindow(Root.ActualTheme, RequireStore(), OpenCatalogResourceAsync);
            window.Closed += (_, _) => { if (ReferenceEquals(_catalogWindow, window)) _catalogWindow = null; };
            _catalogWindow = window;
        }
        return _catalogWindow;
    }
    private async Task OpenExternalSearchAsync(ExternalSearchCard card)
    {
        if (_closed || _openingExternalSearch || _operation is not null) return;
        _openingExternalSearch = true;
        try
        {
            var window = GetCatalogWindow(); window.Activate();
            await window.OpenSearchResultAsync(card);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!_closed) ShowError(error is InvalidOperationException ? error.Message : "无法打开目录搜索结果，请重试。");
        }
        finally { _openingExternalSearch = false; }
    }
}
