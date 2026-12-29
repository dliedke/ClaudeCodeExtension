/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Unit tests for the Classic icon style's spinner: one frame at a time, moving only while it is on screen.
 *
 * *******************************************************************************************************************/

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using ClaudeCodeVS.UI;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ClaudeCodeExtension.Tests
{
    [TestClass]
    public class GlyphSpinnerTests
    {
        [TestMethod]
        public void SpinsOneFrameAtATimeAndOnlyWhileVisible()
        {
            MarkdownFormattingTests.RunOnSta(() =>
            {
                var spinner = new GlyphSpinner();
                using (var source = new HwndSource(new HwndSourceParameters("GlyphSpinnerTests", 50, 50) { WindowStyle = 0 }))
                {
                    source.RootVisual = spinner;
                    Assert.IsTrue(spinner.IsVisible);

                    List<int> seen = Watch(spinner, TimeSpan.FromSeconds(1));
                    CollectionAssert.AreEquivalent(new[] { 0, 1, 2, 3 }, seen.Distinct().ToArray());

                    spinner.Visibility = Visibility.Collapsed;
                    Assert.IsFalse(spinner.Children.Cast<UIElement>().Any(frame => frame.HasAnimatedProperties));

                    spinner.Visibility = Visibility.Visible;
                    Assert.IsTrue(Watch(spinner, TimeSpan.FromSeconds(1)).Distinct().Count() > 1, "spins again");
                }
            });
        }

        /// <summary>The index of the visible frame at every sample.</summary>
        private static List<int> Watch(GlyphSpinner spinner, TimeSpan time)
        {
            var seen = new List<int>();
            var loop = new DispatcherFrame();
            DateTime end = DateTime.UtcNow + time;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
            timer.Tick += delegate
            {
                int[] visible = Enumerable.Range(0, spinner.Children.Count).Where(i => spinner.Children[i].Opacity > 0.5).ToArray();
                seen.Add(visible.Length == 1 ? visible[0] : -1);
                if (DateTime.UtcNow >= end) loop.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(loop);
            timer.Stop();
            return seen;
        }
    }
}
