using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Maktaby.Helpers;

/// <summary>
/// One-shot pop animation for the icon of an item being opened (Box items and Folder Portal
/// items, in both Icons and Details views). Animates the first Image inside the item container
/// so the label/row geometry never moves; falls back to the container when no Image exists.
/// </summary>
internal static class ItemOpenAnimation
{
    private const double PeakScale = 1.24;
    private static readonly TimeSpan UpDuration = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan DownDuration = TimeSpan.FromMilliseconds(220);

    public static void Play(DependencyObject? itemContainer)
    {
        if (itemContainer is null)
        {
            return;
        }

        try
        {
            FrameworkElement? target = FindIcon(itemContainer) ?? itemContainer as FrameworkElement;
            if (target is null)
            {
                return;
            }

            if (target.RenderTransform is not ScaleTransform transform || transform.IsFrozen)
            {
                transform = new ScaleTransform(1, 1);
                target.RenderTransform = transform;
            }
            target.RenderTransformOrigin = new Point(0.5, 0.5);

            transform.BeginAnimation(ScaleTransform.ScaleXProperty, CreateScaleAnimation());
            transform.BeginAnimation(ScaleTransform.ScaleYProperty, CreateScaleAnimation());
        }
        catch
        {
            // Animation is decorative; never let it interfere with opening the item.
        }
    }

    private static DoubleAnimationUsingKeyFrames CreateScaleAnimation()
    {
        var animation = new DoubleAnimationUsingKeyFrames
        {
            Duration = new Duration(UpDuration + DownDuration),
            FillBehavior = FillBehavior.Stop,
        };
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(PeakScale, KeyTime.FromTimeSpan(UpDuration))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        });
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(UpDuration + DownDuration))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        });
        animation.Freeze();
        return animation;
    }

    private static FrameworkElement? FindIcon(DependencyObject root)
    {
        if (root is Image)
        {
            return (FrameworkElement)root;
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            FrameworkElement? found = FindIcon(VisualTreeHelper.GetChild(root, i));
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }
}
