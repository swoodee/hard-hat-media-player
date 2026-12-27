using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace HardHatMediaPlayer.Controls;

/// <summary>Short entrance animations. Off when Windows' "Animation effects" setting is off.</summary>
public static class Motion
{
    private static readonly IEasingFunction Ease = new CubicEase { EasingMode = EasingMode.EaseOut };

    /// <summary>Fades an element in while it slides the last few pixels into place.</summary>
    public static void Enter(FrameworkElement element, double fromX = 0, double fromY = 0, int ms = 160)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var time = TimeSpan.FromMilliseconds(ms);
        // FillBehavior.Stop: afterwards the element is back to its own values, so code can still set them.
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, time) { FillBehavior = FillBehavior.Stop });
        var slide = new TranslateTransform();
        element.RenderTransform = slide;
        if (fromX != 0) slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, 0, time) { EasingFunction = Ease });
        if (fromY != 0) slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, time) { EasingFunction = Ease });
    }

    /// <summary>Plays <see cref="Enter"/> every time the element becomes visible.</summary>
    public static void EnterWhenShown(FrameworkElement element, double fromX = 0, double fromY = 0, int ms = 160) =>
        element.IsVisibleChanged += (_, e) => { if (e.NewValue is true) Enter(element, fromX, fromY, ms); };
}
