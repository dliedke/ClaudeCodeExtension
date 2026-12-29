/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: The Classic icon style's ◐◓◑◒ spinner, shared by the status line, running tool cards and the running
 *          subagents strip.
 *
 * *******************************************************************************************************************/

using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace ClaudeCodeVS.UI
{
    /// <summary>
    /// All frames are drawn once, on top of each other, and an animation only switches which one is
    /// visible: no text or layout change per frame, and the pace comes from WPF's animation clock
    /// instead of a timer that other work on the UI thread holds up. It spins whenever it is on screen,
    /// so hiding it is all it takes to stop it. Font and color are inherited, like a TextBlock's.
    /// </summary>
    public sealed class GlyphSpinner : Grid
    {
        /// <summary>
        /// Geometric Shapes rather than the braille cells most CLI spinners use: braille is absent from
        /// Segoe UI and only renders through a fallback font, which lands at a different size and
        /// baseline than the text beside it.
        /// </summary>
        private static readonly string[] Glyphs = { "◐", "◓", "◑", "◒" };

        /// <summary>Fast enough to read as motion, cheap enough to ignore.</summary>
        internal static readonly TimeSpan FrameTime = TimeSpan.FromMilliseconds(120);

        private static readonly DoubleAnimationUsingKeyFrames[] Animations = CreateAnimations();

        public GlyphSpinner()
        {
            for (int i = 0; i < Glyphs.Length; i++)
            {
                Children.Add(new TextBlock
                {
                    Text = Glyphs[i],
                    Opacity = i == 0 ? 1 : 0,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
            }

            IsVisibleChanged += (sender, e) => Animate(IsVisible);
        }

        private void Animate(bool spin)
        {
            for (int i = 0; i < Children.Count; i++)
            {
                Children[i].BeginAnimation(OpacityProperty, spin ? Animations[i] : null);
            }
        }

        private static DoubleAnimationUsingKeyFrames[] CreateAnimations()
        {
            var animations = new DoubleAnimationUsingKeyFrames[Glyphs.Length];
            for (int i = 0; i < animations.Length; i++)
            {
                var animation = new DoubleAnimationUsingKeyFrames
                {
                    Duration = TimeSpan.FromTicks(FrameTime.Ticks * Glyphs.Length),
                    RepeatBehavior = RepeatBehavior.Forever
                };

                for (int step = 0; step < Glyphs.Length; step++)
                {
                    animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(step == i ? 1 : 0,
                        KeyTime.FromTimeSpan(TimeSpan.FromTicks(FrameTime.Ticks * step))));
                }

                // 25 fps: a frame lasts exactly three ticks.
                Timeline.SetDesiredFrameRate(animation, 25);
                animation.Freeze();
                animations[i] = animation;
            }

            return animations;
        }
    }
}
