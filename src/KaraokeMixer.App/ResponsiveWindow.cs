using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;

namespace KaraokeMixer.App;

public static class ResponsiveWindow
{
    private sealed class State(Window window)
    {
        public readonly double MinWidth = window.MinWidth, MinHeight = window.MinHeight;
        public readonly double MaxWidth = window.MaxWidth, MaxHeight = window.MaxHeight;
        public bool Applying;
    }
    private static readonly ConditionalWeakTable<Window, State> windows = new();
    private static readonly DataTemplate wrappedContent = WrapTemplate();

    public static void Apply(Window window)
    {
        if (windows.TryGetValue(window, out _)) return;
        var state = new State(window); windows.Add(window, state);
        void Refresh(object? sender, EventArgs args)
        {
            if (window.Left >= -10000 || double.IsNaN(window.Left)) Clamp(window, state);
            if (window.Content is StackPanel panel)
            {
                window.Content = null;
                window.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            }
            if (window.IsLoaded) Prepare(window);
        }
        window.SourceInitialized += Refresh;
        window.Loaded += Refresh;
        window.LocationChanged += Refresh;
        window.StateChanged += Refresh;
        window.Closed += (_, _) => { window.SourceInitialized -= Refresh; window.Loaded -= Refresh; window.LocationChanged -= Refresh; window.StateChanged -= Refresh; };
        Refresh(window, EventArgs.Empty);
    }
    private static void Clamp(Window window, State state)
    {
        if (state.Applying) return;
        if (window.WindowState != WindowState.Normal)
        {
            // F11/video fullscreen uses a borderless maximized window. Retaining
            // the normal work-area cap here would leave a strip at the screen edge.
            if (window.WindowState == WindowState.Maximized && window.WindowStyle == WindowStyle.None)
            {
                state.Applying = true;
                try { window.MaxWidth = state.MaxWidth; window.MaxHeight = state.MaxHeight; }
                finally { state.Applying = false; }
            }
            return;
        }
        state.Applying = true;
        try
        {
            Rect area = WorkArea(window);
            double width = Math.Max(1, area.Width), height = Math.Max(1, area.Height);
            window.MinWidth = Math.Min(state.MinWidth, width); window.MinHeight = Math.Min(state.MinHeight, height);
            window.MaxWidth = Math.Min(state.MaxWidth, width); window.MaxHeight = Math.Min(state.MaxHeight, height);
            if (double.IsFinite(window.Width) && window.Width > window.MaxWidth) window.Width = window.MaxWidth;
            if (double.IsFinite(window.Height) && window.Height > window.MaxHeight) window.Height = window.MaxHeight;
            if (window.IsLoaded)
            {
                if (double.IsFinite(window.Left)) window.Left = Math.Clamp(window.Left, area.Left, Math.Max(area.Left, area.Right - window.ActualWidth));
                if (double.IsFinite(window.Top)) window.Top = Math.Clamp(window.Top, area.Top, Math.Max(area.Top, area.Bottom - window.ActualHeight));
            }
        }
        finally { state.Applying = false; }
    }
    private static Rect WorkArea(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero && window.Owner != null) handle = new WindowInteropHelper(window.Owner).Handle;
        if (handle == IntPtr.Zero) return SystemParameters.WorkArea;
        var monitor = MonitorFromWindow(handle, 2); var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return SystemParameters.WorkArea;
        var transform = PresentationSource.FromVisual(window)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        return new Rect(transform.Transform(new Point(info.Work.Left, info.Work.Top)), transform.Transform(new Point(info.Work.Right, info.Work.Bottom)));
    }
    private static void Prepare(DependencyObject root)
    {
        if (root is ButtonBase button)
        {
            button.MinHeight = Math.Max(32, button.MinHeight);
            if (button.Content is string && button.ContentTemplate == null) button.ContentTemplate = wrappedContent;
        }
        if (root is ComboBox combo) combo.MinHeight = Math.Max(32, combo.MinHeight);
        if (root is TextBox text) text.MinHeight = Math.Max(32, text.MinHeight);
        if (root is TextBlock block && block.TemplatedParent == null) block.TextWrapping = TextWrapping.Wrap;
        if (root is not Visual) return;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) Prepare(VisualTreeHelper.GetChild(root, i));
    }
    private static DataTemplate WrapTemplate()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding()); text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        text.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
        return new DataTemplate { VisualTree = text };
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public int Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, int flags);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
}

// Cards share available width and move to the next row without shrinking text.
public sealed class AdaptiveColumns : Panel
{
    public static readonly DependencyProperty MinColumnWidthProperty = DependencyProperty.Register(nameof(MinColumnWidth), typeof(double), typeof(AdaptiveColumns), new FrameworkPropertyMetadata(280d, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty MaxColumnsProperty = DependencyProperty.Register(nameof(MaxColumns), typeof(int), typeof(AdaptiveColumns), new FrameworkPropertyMetadata(3, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(nameof(Gap), typeof(double), typeof(AdaptiveColumns), new FrameworkPropertyMetadata(14d, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty FirstColumnWeightProperty = DependencyProperty.Register(nameof(FirstColumnWeight), typeof(double), typeof(AdaptiveColumns), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public double MinColumnWidth { get => (double)GetValue(MinColumnWidthProperty); set => SetValue(MinColumnWidthProperty, value); }
    public int MaxColumns { get => (int)GetValue(MaxColumnsProperty); set => SetValue(MaxColumnsProperty, value); }
    public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }
    public double FirstColumnWeight { get => (double)GetValue(FirstColumnWeightProperty); set => SetValue(FirstColumnWeightProperty, value); }
    public int CurrentColumns { get; private set; } = 1;
    private int Columns(double width) => Math.Clamp((int)Math.Floor((Math.Max(0, width) + Math.Max(0, Gap)) / (Math.Max(1, MinColumnWidth) + Math.Max(0, Gap))), 1, Math.Max(1, MaxColumns));
    private double CellWidth(double width, int column)
    {
        double available = Math.Max(0, width - Math.Max(0, Gap) * (CurrentColumns - 1));
        double weight = double.IsFinite(FirstColumnWeight) && FirstColumnWeight > 0 ? FirstColumnWeight : 1;
        return CurrentColumns == 2 ? available * (column == 0 ? weight : 1) / (weight + 1) : available / CurrentColumns;
    }
    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsFinite(availableSize.Width) ? Math.Max(0, availableSize.Width) : Math.Max(1, MinColumnWidth) * Math.Max(1, MaxColumns) + Math.Max(0, Gap) * Math.Max(0, MaxColumns - 1);
        CurrentColumns = Columns(width); double gap = Math.Max(0, Gap);
        double total = 0, row = 0; int column = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(CellWidth(width, column), double.PositiveInfinity)); if (child.Visibility == Visibility.Collapsed) continue;
            row = Math.Max(row, child.DesiredSize.Height);
            if (++column == CurrentColumns) { total += row + gap; row = 0; column = 0; }
        }
        if (column > 0) total += row; else if (total > 0) total -= gap;
        return new Size(width, total);
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        var children = InternalChildren.Cast<UIElement>().Where(child => child.Visibility != Visibility.Collapsed).ToArray();
        CurrentColumns = Columns(finalSize.Width); double gap = Math.Max(0, Gap), top = 0;
        for (int first = 0; first < children.Length; first += CurrentColumns)
        {
            double height = children.Skip(first).Take(CurrentColumns).Max(child => child.DesiredSize.Height);
            double left = 0;
            for (int column = 0; column < CurrentColumns && first + column < children.Length; column++)
            {
                double cell = CellWidth(finalSize.Width, column);
                children[first + column].Arrange(new Rect(left, top, cell, height));
                left += cell + gap;
            }
            top += height + gap;
        }
        return finalSize;
    }
}
