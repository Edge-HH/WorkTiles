using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Windows.Graphics;

namespace WorkTiles;

public sealed partial class MainWindow
{
    private InputNonClientPointerSource? _nonClientInput;
    private RectInt32[] _passthroughRects = [];

    /// <summary>
    /// 整条顶栏由 SetTitleBar(TopBarHost) 接管拖拽；项目命令按钮叠在标题栏上，
    /// 需要用 Passthrough 把按钮矩形还给 XAML，否则按钮收不到点击。
    /// </summary>
    private void InitializeTitleBarRegions()
    {
        if (_appWindow is null) return;
        try
        {
            _nonClientInput = InputNonClientPointerSource.GetForWindowId(_appWindow.Id);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog(ex);
            return;
        }

        // 顶栏随项目命令的显隐、窗口尺寸和 DPI 变化，命中区域要跟着重算。
        TopBarHost.LayoutUpdated += (_, _) => UpdateTitleBarRegions();
        TopBarHost.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => UpdateTitleBarRegions());
        ProjectCommands.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => UpdateTitleBarRegions());
        RootShell.SizeChanged += (_, _) => UpdateTitleBarRegions();
        RootShell.Loaded += (_, _) =>
        {
            if (RootShell.XamlRoot is { } root) root.Changed += (_, _) => UpdateTitleBarRegions();
            UpdateTitleBarRegions();
        };
        UpdateTitleBarRegions();
    }

    private void UpdateTitleBarRegions()
    {
        if (_nonClientInput is null || RootShell.XamlRoot is not { } xamlRoot) return;

        RectInt32[] passthrough = [];
        if (TopBarHost.Visibility == Visibility.Visible
            && ProjectCommands.Visibility == Visibility.Visible
            && ProjectCommands.ActualWidth > 0 && ProjectCommands.ActualHeight > 0)
        {
            passthrough = [ToPhysicalBounds(ProjectCommands, xamlRoot.RasterizationScale)];
        }

        if (!passthrough.SequenceEqual(_passthroughRects))
        {
            _passthroughRects = passthrough;
            if (passthrough.Length == 0) _nonClientInput.ClearRegionRects(NonClientRegionKind.Passthrough);
            else _nonClientInput.SetRegionRects(NonClientRegionKind.Passthrough, passthrough);
        }
    }

    /// <summary>把元素在窗口客户区内的 DIP 边界换算成非客户区命中测试使用的物理像素。</summary>
    private RectInt32 ToPhysicalBounds(FrameworkElement element, double scale)
    {
        Rect bounds = element.TransformToVisual(RootShell).TransformBounds(
            new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        int x = (int)Math.Round(bounds.X * scale);
        int y = (int)Math.Round(bounds.Y * scale);
        int width = (int)Math.Round(bounds.Width * scale);
        int height = (int)Math.Round(bounds.Height * scale);
        return new RectInt32(x, y, width, height);
    }
}
