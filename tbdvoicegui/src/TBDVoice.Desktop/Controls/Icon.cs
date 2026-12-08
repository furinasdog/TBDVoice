using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TBDVoice.Desktop.Controls;

/// <summary>Lucide outlines in their original 24-unit view box; inherits the control foreground.</summary>
public sealed class Icon : Control
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string), typeof(Icon),
        new FrameworkPropertyMetadata("messages-square", FrameworkPropertyMetadataOptions.AffectsRender));

    static Icon()
    {
        WidthProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(18d));
        HeightProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(18d));
        FocusableProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(false));
        IsHitTestVisibleProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(false));
    }

    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (TryFindResource("Lucide." + Kind) is not Geometry geometry) return;
        var scale = Math.Min(ActualWidth, ActualHeight) / 24;
        var pen = new Pen(Foreground, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        drawingContext.PushTransform(new TranslateTransform((ActualWidth - scale * 24) / 2, (ActualHeight - scale * 24) / 2));
        drawingContext.PushTransform(new ScaleTransform(scale, scale));
        drawingContext.DrawGeometry(null, pen, geometry);
        drawingContext.Pop(); drawingContext.Pop();
    }
}
