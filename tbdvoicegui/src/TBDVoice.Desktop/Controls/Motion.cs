using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace TBDVoice.Desktop.Controls;

/// <summary>Short render-only transitions. Windows' animation preference is shared by every transition.</summary>
public static class Motion
{
    public static Duration HoverDuration => DurationFor(140);
    public static Duration PressDuration => DurationFor(90);
    public static Duration ReleaseDuration => DurationFor(180);
    private static Duration DurationFor(int milliseconds) => new(TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? milliseconds : 0));

    public static readonly DependencyProperty RevealProperty = DependencyProperty.RegisterAttached("Reveal", typeof(bool), typeof(Motion),
        new PropertyMetadata(false, RevealChanged));
    public static void SetReveal(DependencyObject target, bool value) => target.SetValue(RevealProperty, value);
    public static bool GetReveal(DependencyObject target) => (bool)target.GetValue(RevealProperty);

    public static readonly DependencyProperty WindowEntranceProperty = DependencyProperty.RegisterAttached("WindowEntrance", typeof(bool), typeof(Motion),
        new PropertyMetadata(false, EntranceChanged));
    public static void SetWindowEntrance(DependencyObject target, bool value) => target.SetValue(WindowEntranceProperty, value);
    public static bool GetWindowEntrance(DependencyObject target) => (bool)target.GetValue(WindowEntranceProperty);

    private static void EntranceChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not Window window) return;
        if ((bool)args.NewValue) window.ContentRendered += WindowRendered;
        else window.ContentRendered -= WindowRendered;
    }
    private static void WindowRendered(object? sender, EventArgs args)
    {
        if (sender is Window { Content: FrameworkElement content }) Reveal(content, 4, 200);
    }
    private static void RevealChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement element) return;
        if ((bool)args.NewValue) { element.Loaded += Loaded; element.IsVisibleChanged += VisibilityChanged; }
        else { element.Loaded -= Loaded; element.IsVisibleChanged -= VisibilityChanged; }
    }
    private static void Loaded(object sender, RoutedEventArgs args)
    {
        var element = (FrameworkElement)sender;
        if (element.IsVisible) Reveal(element, 6, 220);
    }
    private static void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        var element = (FrameworkElement)sender;
        if ((bool)args.NewValue && element.IsLoaded) Reveal(element, 6, 220);
    }
    private static void Reveal(FrameworkElement element, double distance, int milliseconds)
    {
        // Detached UI checks and previews retain their final state without creating a desktop window.
        if (!SystemParameters.ClientAreaAnimation || PresentationSource.FromVisual(element) is null) return;
        var translate = new TranslateTransform();
        element.RenderTransform = translate;
        var duration = DurationFor(milliseconds);
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, duration)
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
        translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(distance, 0, duration)
        { EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
    }
}
