using System;
using System.Windows;
using Fanito.Core;
using Fanito.Models;

namespace Fanito.UI;

public partial class PanelWindow
{
    /// <summary>
    /// Exercises the real deferred controls during a demo render run. This never shows a
    /// window or saves settings, and is deliberately separate from real desktop input tests.
    /// </summary>
    internal void VerifyDisplayRegression()
    {
        if (!_app.IsDemo || IsVisible)
            throw new InvalidOperationException("Display regression requires an offscreen demo render.");

        PanelStyle originalStyle = _app.Settings.PanelStyle;
        FanMode originalMode = _app.Fans.Mode;
        try
        {
            // A render can start with a saved Detailed preference. A fresh, never-shown
            // window ensures that the checks still cover the first lazy construction.
            _app.Settings.PanelStyle = PanelStyle.Compact;
            var probe = new PanelWindow();
            Require(!probe._detailedCreated, "Compact construction created detailed controls.");
            probe.ApplyProbeStyle(PanelStyle.Strip);
            Require(!probe._detailedCreated, "Switching to Strip created detailed controls.");
            probe.ApplyProbeStyle(PanelStyle.Compact);
            Require(!probe._detailedCreated, "Returning to Compact created detailed controls.");

            _app.Fans.SetMode(FanMode.Quiet);
            probe.ApplyProbeStyle(PanelStyle.Detailed);
            Require(probe._detailedCreated && _app.Fans.Mode == FanMode.Quiet,
                "First Detailed construction changed the active demo fan mode.");
            Require(probe.ModeQuiet.IsChecked == true,
                "The first Detailed mode selection did not reflect the active mode.");
            var detailed = probe.LayoutRoot;
            var chart = probe.Chart;
            probe.ApplyProbeStyle(PanelStyle.Strip);
            Require(probe.LayoutRoot.Visibility == Visibility.Collapsed,
                "Strip left the detailed controls visible.");
            probe.ApplyProbeStyle(PanelStyle.Compact);
            probe.ApplyProbeStyle(PanelStyle.Detailed);
            Require(ReferenceEquals(detailed, probe.LayoutRoot) && ReferenceEquals(chart, probe.Chart),
                "A style round trip rebuilt the detailed visual tree.");
            Require(_app.Fans.Mode == FanMode.Quiet && probe.ModeQuiet.IsChecked == true,
                "A style round trip changed the demo fan mode.");

            // The never-shown Window has its own pending, unconstrained layout pass.
            // Detach the test surface so UpdateLayout cannot replace the bounded viewport
            // below with the Window's initial content slot.
            probe.Content = null;
            probe.MinimalScroll.ApplyTemplate();
            probe.Scroll.ApplyTemplate();

            var unavailable = new Snapshot
            {
                Sample = new Sample { Time = DateTime.Now },
                SensorError = "传感器错误：" + new string('错', 1200),
                FanError = "风扇控制失败，已请求交还固件",
                FanNote = "保护状态：等待可靠温度读数",
            };
            foreach (PanelStyle style in new[] { PanelStyle.Compact, PanelStyle.Strip })
            {
                probe.ApplyProbeStyle(style);
                probe.Update(unavailable);
                const double width = 230;
                probe.SurfaceRoot.Measure(new Size(width, 170));
                probe.SurfaceRoot.Arrange(new Rect(0, 0, width, 170));
                probe.SurfaceRoot.UpdateLayout();
                App.Log($"display regression {style}: surface {probe.SurfaceRoot.ActualWidth}x{probe.SurfaceRoot.ActualHeight}, viewport {probe.MinimalScroll.ViewportWidth}x{probe.MinimalScroll.ViewportHeight}, extent {probe.MinimalScroll.ExtentWidth}x{probe.MinimalScroll.ExtentHeight}");
                Require(probe.MinimalError.Visibility == Visibility.Visible
                    && probe.MinimalError.Text.Contains(unavailable.SensorError!)
                    && probe.MinimalError.Text.Contains(unavailable.FanError!),
                    "A minimal style omitted a failure message.");
                Require(probe.MinimalScroll.ViewportHeight > 0
                    && probe.MinimalScroll.ScrollableHeight > 0,
                    "A long minimal-style error could not scroll on a short screen.");
                probe.MinimalScroll.ScrollToEnd();
                probe.SurfaceRoot.UpdateLayout();
                Require(probe.MinimalScroll.VerticalOffset > 0,
                    "A minimal-style error could not be reached by scrolling.");
                Require(probe.MinimalScroll.ScrollableWidth > 0,
                    "A minimal style could not scroll horizontally on a narrow screen.");
                probe.MinimalScroll.ScrollToRightEnd();
                probe.SurfaceRoot.UpdateLayout();
                Require(probe.MinimalScroll.HorizontalOffset > 0,
                    "A minimal style could not reach its right edge on a narrow screen.");
            }
            probe.ApplyProbeStyle(PanelStyle.Detailed);
            probe.SurfaceRoot.Measure(new Size(230, 170));
            probe.SurfaceRoot.Arrange(new Rect(0, 0, 230, 170));
            probe.SurfaceRoot.UpdateLayout();
            Require(probe.Scroll.ScrollableWidth > 0 && probe.Scroll.ScrollableHeight > 0,
                "Detailed content could not scroll on a narrow, short screen.");
            probe.Scroll.ScrollToEnd();
            probe.SurfaceRoot.UpdateLayout();
            probe.Scroll.ScrollToRightEnd();
            probe.SurfaceRoot.UpdateLayout();
            App.Log($"display regression Detailed: offset {probe.Scroll.HorizontalOffset}x{probe.Scroll.VerticalOffset}, range {probe.Scroll.ScrollableWidth}x{probe.Scroll.ScrollableHeight}");
            Require(probe.Scroll.HorizontalOffset > 0 && probe.Scroll.VerticalOffset > 0,
                "Detailed content could not reach its far edges on a narrow, short screen.");
            App.Log("display regression passed: lazy controls, mode preservation, reuse, long-error scrolling");
        }
        finally
        {
            _app.Settings.PanelStyle = originalStyle;
            _app.Fans.SetMode(originalMode);
            UpdateDetailDemand();
        }
    }

    private void ApplyProbeStyle(PanelStyle style)
    {
        _app.Settings.PanelStyle = style;
        ApplyDisplayStyle();
        Update(_app.Monitor.Latest);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
