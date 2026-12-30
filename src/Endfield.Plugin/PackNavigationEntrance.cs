using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI.ViewManagement;

namespace Endfield.Plugin;

public static class PackNavigationEntrance
{
    private const double HoldMs = 150.0;
    private const double SlideMs = 300.0;
    private const float OffsetY = 140f;

    private static readonly Vector2 InEase1 = new(0.1f, 0.9f);
    private static readonly Vector2 InEase2 = new(0.2f, 1.0f);

    public static void Play(FrameworkElement root, double speed = 1.0)
    {
        if (root is null)
        {
            return;
        }
        if (speed <= 0)
        {
            speed = 1.0;
        }
        try
        {
            if (!new UISettings().AnimationsEnabled)
            {
                return;
            }
        }
        catch
        {

        }

        Visual vis = ElementCompositionPreview.GetElementVisual(root);
        Compositor compositor = vis.Compositor;
        Vector3 baseOffset = vis.Offset;
        Vector3 from = baseOffset + new Vector3(0f, OffsetY, 0f);

        double total = HoldMs + SlideMs;
        float hold = (float)(HoldMs / total);
        CompositionEasingFunction ease = compositor.CreateCubicBezierEasingFunction(InEase1, InEase2);

        var translate = compositor.CreateVector3KeyFrameAnimation();
        translate.InsertKeyFrame(0f, from);
        translate.InsertKeyFrame(hold, from);
        translate.InsertKeyFrame(1f, baseOffset, ease);
        translate.Duration = TimeSpan.FromMilliseconds(total / speed);

        var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0f, 0f);
        opacity.InsertKeyFrame(hold, 0f);
        opacity.InsertKeyFrame(hold + 0.0001f, 1f);
        opacity.Duration = TimeSpan.FromMilliseconds(total / speed);

        vis.Offset = from;
        vis.Opacity = 0f;

        CompositionScopedBatch batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        batch.Completed += (_, _) =>
        {
            vis.StopAnimation("Offset");
            vis.StopAnimation("Opacity");
            vis.Offset = baseOffset;
            vis.Opacity = 1f;
        };
        vis.StartAnimation("Offset", translate);
        vis.StartAnimation("Opacity", opacity);
        batch.End();
    }

    public static void PlayFade(FrameworkElement root, double durationMs = 80.0)
    {
        if (root is null)
        {
            return;
        }
        if (durationMs <= 0)
        {
            durationMs = 80.0;
        }
        try
        {
            if (!new UISettings().AnimationsEnabled)
            {
                return;
            }
        }
        catch
        {

        }

        Visual vis = ElementCompositionPreview.GetElementVisual(root);
        Compositor compositor = vis.Compositor;

        var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0f, 0.85f);
        opacity.InsertKeyFrame(1f, 1f);
        opacity.Duration = TimeSpan.FromMilliseconds(durationMs);

        vis.Opacity = 0.85f;

        CompositionScopedBatch batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        batch.Completed += (_, _) =>
        {
            vis.StopAnimation("Opacity");
            vis.Opacity = 1f;
        };
        vis.StartAnimation("Opacity", opacity);
        batch.End();
    }

    public static void PlaySlideUp(FrameworkElement root, double speed = 1.0)
    {
        if (root is null)
        {
            return;
        }
        if (speed <= 0)
        {
            speed = 1.0;
        }
        try
        {
            if (!new UISettings().AnimationsEnabled)
            {
                return;
            }
        }
        catch
        {

        }

        Visual vis = ElementCompositionPreview.GetElementVisual(root);
        Compositor compositor = vis.Compositor;
        Vector3 baseOffset = vis.Offset;
        Vector3 from = baseOffset + new Vector3(0f, OffsetY, 0f);

        CompositionEasingFunction ease = compositor.CreateCubicBezierEasingFunction(InEase1, InEase2);

        var translate = compositor.CreateVector3KeyFrameAnimation();
        translate.InsertKeyFrame(0f, from);
        translate.InsertKeyFrame(1f, baseOffset, ease);
        translate.Duration = TimeSpan.FromMilliseconds(SlideMs / speed);

        vis.Offset = from;

        CompositionScopedBatch batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        batch.Completed += (_, _) =>
        {
            vis.StopAnimation("Offset");
            vis.Offset = baseOffset;
        };
        vis.StartAnimation("Offset", translate);
        batch.End();
    }

    public static void ClipToBounds(FrameworkElement host)
    {
        if (host is null)
        {
            return;
        }
        Visual vis = ElementCompositionPreview.GetElementVisual(host);
        vis.Clip = vis.Compositor.CreateInsetClip();
    }

    private const double SnappyDurationMs = 200.0;
    private const double SnappyFadeMs = 120.0;
    private const float SnappyOffsetY = 48f;

    public static void PlaySnappy(FrameworkElement root, double speed = 1.0)
    {
        if (root is null)
        {
            return;
        }
        if (speed <= 0)
        {
            speed = 1.0;
        }
        try
        {
            if (!new UISettings().AnimationsEnabled)
            {
                return;
            }
        }
        catch
        {

        }

        Visual vis = ElementCompositionPreview.GetElementVisual(root);
        Compositor compositor = vis.Compositor;
        Vector3 baseOffset = vis.Offset;
        Vector3 from = baseOffset + new Vector3(0f, SnappyOffsetY, 0f);

        CompositionEasingFunction ease = compositor.CreateCubicBezierEasingFunction(InEase1, InEase2);

        var translate = compositor.CreateVector3KeyFrameAnimation();
        translate.InsertKeyFrame(0f, from);
        translate.InsertKeyFrame(1f, baseOffset, ease);
        translate.Duration = TimeSpan.FromMilliseconds(SnappyDurationMs / speed);

        var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0f, 0f);
        opacity.InsertKeyFrame(1f, 1f);
        opacity.Duration = TimeSpan.FromMilliseconds(SnappyFadeMs / speed);

        vis.Offset = from;
        vis.Opacity = 0f;

        CompositionScopedBatch batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        batch.Completed += (_, _) =>
        {
            vis.StopAnimation("Offset");
            vis.StopAnimation("Opacity");
            vis.Offset = baseOffset;
            vis.Opacity = 1f;
        };
        vis.StartAnimation("Offset", translate);
        vis.StartAnimation("Opacity", opacity);
        batch.End();
    }
}
