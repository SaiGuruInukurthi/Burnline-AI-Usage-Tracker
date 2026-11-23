//
//  UsageChart.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineUI;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;

namespace Burnline.Views;

/// <summary>
/// The range's usage as bars over a value axis: the plain chart the
/// dashboard draws while the medals and pixel scenes wait for phase 5.
/// It owns a <see cref="CanvasControl"/> (which is sealed, so this is
/// composition, not inheritance) and renders only what it is handed — a
/// bar per bucket, gridlines, one axis label — drawing nothing at all
/// when it is not on screen.
/// </summary>
public sealed class UsageChart
{
    private readonly CanvasControl control;
    private IReadOnlyList<double> values = [];
    private Func<double, string> label = value =>
        value.ToString("0", System.Globalization.CultureInfo.InvariantCulture);

    private static readonly Windows.UI.Color gridline =
        Windows.UI.Color.FromArgb(255, 42, 42, 50);
    private static readonly Windows.UI.Color bar =
        Windows.UI.Color.FromArgb(255, 229, 136, 64);
    private static readonly Windows.UI.Color text =
        Windows.UI.Color.FromArgb(255, 154, 154, 165);

    public UsageChart(CanvasControl control)
    {
        this.control = control;
        control.ClearColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
        control.Draw += OnDraw;
    }

    /// <summary>The control the hosting view places in its tree.</summary>
    public CanvasControl Control => control;

    /// <summary>Replaces what the chart shows. An empty list draws an
    /// empty axis, never a stale range.</summary>
    public void Show(IReadOnlyList<double> values, Func<double, string> label)
    {
        this.values = values;
        this.label = label;
        control.Invalidate();
    }

    private void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var session = args.DrawingSession;
        var width = (float)sender.ActualWidth;
        var height = (float)sender.ActualHeight;
        if (width <= 0 || height <= 0)
            return;

        var largest = values.Count == 0 ? 0 : values.Max();
        var top = ChartScale.AxisMax(largest);
        var chartHeight = height - 24f;

        for (var line = 0; line <= ChartScale.Divisions; line++)
        {
            var y = chartHeight * line / ChartScale.Divisions;
            session.FillRectangle(0, y, width, 1, gridline);
        }

        if (values.Count == 0 || largest <= 0)
        {
            session.DrawText("No usage in this range.", 0, chartHeight / 2 - 8, text);
            return;
        }

        var slot = width / values.Count;
        var barWidth = (float)Math.Max(2, slot * 0.62);
        for (var index = 0; index < values.Count; index++)
        {
            var share = (float)Math.Min(1, values[index] / top);
            var barHeight = share * (chartHeight - 4f);
            var x = index * slot + (slot - barWidth) / 2;
            session.FillRectangle(x, chartHeight - barHeight, barWidth, barHeight, bar);
        }

        session.DrawText(label(top), 0, chartHeight + 4, text);
    }
}
