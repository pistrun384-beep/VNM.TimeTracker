using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace VNM.TimeTracker.Desktop;

public enum Entrance { None, Rise, Fade, Bar }

public static class Motion
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(Motion),
        new FrameworkPropertyMetadata(SystemParameters.ClientAreaAnimation, FrameworkPropertyMetadataOptions.Inherits));
    public static bool GetEnabled(DependencyObject target) => (bool)target.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject target, bool value) => target.SetValue(EnabledProperty, value);

    // Templates use these only on dedicated visual layers, never on rows or scroll hosts.
    public static readonly DependencyProperty ShowProperty = DependencyProperty.RegisterAttached(
        "Show", typeof(Entrance), typeof(Motion), new PropertyMetadata(Entrance.None, OnShowChanged));
    public static Entrance GetShow(DependencyObject target) => (Entrance)target.GetValue(ShowProperty);
    public static void SetShow(DependencyObject target, Entrance value) => target.SetValue(ShowProperty, value);

    public static readonly DependencyProperty LitProperty = DependencyProperty.RegisterAttached(
        "Lit", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnLitChanged));
    public static bool GetLit(DependencyObject target) => (bool)target.GetValue(LitProperty);
    public static void SetLit(DependencyObject target, bool value) => target.SetValue(LitProperty, value);

    private static readonly DoubleAnimation Light = Transition(0, 1, 90);
    private static readonly DoubleAnimation Dim = Transition(1, 0, 125);
    private static readonly DoubleAnimation Rise = Transition(5, 0, 155);
    private static readonly DoubleAnimation Fade = Transition(.72, 1, 120);
    private static readonly DoubleAnimation Grow = Transition(0, 1, 235);
    private static readonly DoubleAnimation Turn = Transition(-60, 0, 180);

    private static DoubleAnimation Transition(double from, double to, int ms)
    {
        var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        animation.Freeze();
        return animation;
    }

    private static void OnShowChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is Popup popup)
        {
            popup.Opened -= PopupOpened;
            if (GetShow(popup) == Entrance.Fade) popup.Opened += PopupOpened;
            return;
        }
        var element = (UIElement)sender;
        element.IsVisibleChanged -= VisibleChanged;
        if (GetShow(element) != Entrance.None) element.IsVisibleChanged += VisibleChanged;
    }

    private static void PopupOpened(object? sender, EventArgs args)
    {
        if (sender is Popup { Child: { } child } popup && GetEnabled(popup))
            child.BeginAnimation(UIElement.OpacityProperty, Fade);
    }

    private static void VisibleChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        var element = (UIElement)sender;
        bool play = element.IsVisible && GetEnabled(element);
        switch (GetShow(element))
        {
            case Entrance.Rise:
                if (play && element.RenderTransform == Transform.Identity)
                    element.RenderTransform = new TranslateTransform();
                if (element.RenderTransform is TranslateTransform shift)
                    shift.BeginAnimation(TranslateTransform.YProperty, play ? Rise : null);
                break;
            case Entrance.Bar:
                if (play && element.RenderTransform == Transform.Identity)
                    element.RenderTransform = new ScaleTransform();
                if (element.RenderTransform is ScaleTransform scale)
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, play ? Grow : null);
                break;
            case Entrance.Fade:
                element.BeginAnimation(UIElement.OpacityProperty, play ? Fade : null);
                break;
        }
    }

    private static void OnLitChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var layer = (UIElement)sender;
        double from = layer.Opacity;
        double to = (bool)args.NewValue ? 1 : 0;
        layer.Opacity = to;
        // Reverse from the displayed value when the pointer rapidly crosses a control.
        DoubleAnimation? transition = null;
        if (layer.IsVisible && GetEnabled(layer) && from != to)
            transition = from == 0 ? Light : from == 1 ? Dim : Transition(from, to, to == 1 ? 90 : 125);
        layer.BeginAnimation(UIElement.OpacityProperty, transition, HandoffBehavior.SnapshotAndReplace);
    }

    internal static void TurnIcon(UIElement icon)
    {
        if (!GetEnabled(icon)) return;
        if (icon.RenderTransform is not RotateTransform) icon.RenderTransform = new RotateTransform();
        icon.RenderTransform.BeginAnimation(RotateTransform.AngleProperty, Turn);
    }
}
