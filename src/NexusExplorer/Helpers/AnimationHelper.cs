using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace NexusExplorer.Helpers;

/// <summary>Composition-based implicit animations (run off the UI thread).</summary>
public static class AnimationHelper
{
    private static readonly TimeSpan ShowDuration = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan HideDuration = TimeSpan.FromMilliseconds(140);

    /// <summary>Fades and slides an element when its Visibility changes.</summary>
    public static void AttachSlideFade(UIElement element, float offsetX)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);

        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));

        var showOpacity = compositor.CreateScalarKeyFrameAnimation();
        showOpacity.Target = "Opacity";
        showOpacity.InsertKeyFrame(0f, 0f);
        showOpacity.InsertKeyFrame(1f, 1f, easing);
        showOpacity.Duration = ShowDuration;

        var showSlide = compositor.CreateVector3KeyFrameAnimation();
        showSlide.Target = "Translation";
        showSlide.InsertKeyFrame(0f, new Vector3(offsetX, 0, 0));
        showSlide.InsertKeyFrame(1f, Vector3.Zero, easing);
        showSlide.Duration = ShowDuration;

        var show = compositor.CreateAnimationGroup();
        show.Add(showOpacity);
        show.Add(showSlide);

        var hideOpacity = compositor.CreateScalarKeyFrameAnimation();
        hideOpacity.Target = "Opacity";
        hideOpacity.InsertKeyFrame(1f, 0f);
        hideOpacity.Duration = HideDuration;

        var hideSlide = compositor.CreateVector3KeyFrameAnimation();
        hideSlide.Target = "Translation";
        hideSlide.InsertKeyFrame(1f, new Vector3(offsetX, 0, 0));
        hideSlide.Duration = HideDuration;

        var hide = compositor.CreateAnimationGroup();
        hide.Add(hideOpacity);
        hide.Add(hideSlide);

        ElementCompositionPreview.SetImplicitShowAnimation(element, show);
        ElementCompositionPreview.SetImplicitHideAnimation(element, hide);
    }

    /// <summary>Plays a short fade-up entrance, used when a tab navigates.</summary>
    public static void PlayEntrance(UIElement element)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));

        var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0f, 0f);
        opacity.InsertKeyFrame(1f, 1f, easing);
        opacity.Duration = TimeSpan.FromMilliseconds(200);

        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0f, new Vector3(0, 6, 0));
        slide.InsertKeyFrame(1f, Vector3.Zero, easing);
        slide.Duration = TimeSpan.FromMilliseconds(240);

        visual.StartAnimation("Opacity", opacity);
        visual.StartAnimation("Translation", slide);
    }
}
