//
//  MedalRenderer.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.IO;
using BurnlineCore.Models;
using BurnlineUI.Medals;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using System.Numerics;
using Windows.UI;
using Windows.UI.Text;

namespace BurnlineApp.Medals;

/// <summary>
/// The one Win2D device the medals are drawn on, and the one handler that
/// answers its loss: the cache is disposed and the device replaced once,
/// never a reload storm.
/// </summary>
public sealed class MedalDevice : IDisposable
{
    private const long CacheBudget = 24L * 1024 * 1024;

    private CanvasDevice device;
    private bool recovering;

    public MedalDevice()
    {
        device = CanvasDevice.GetSharedDevice();
        device.DeviceLost += OnDeviceLost;
        Cache = new BoundedCache<string, CanvasRenderTarget>(CacheBudget,
            target => (long)target.SizeInPixels.Width * target.SizeInPixels.Height * 4,
            (_, target) => target.Dispose());
    }

    /// <summary>Medals drawn at rest, by key, bounded in bytes.</summary>
    public BoundedCache<string, CanvasRenderTarget> Cache { get; }

    public CanvasDevice Device
    {
        get
        {
            if (recovering)
            {
                // The lost device cannot make anything; a fresh shared one is
                // made after the loss handler returns.
                recovering = false;
                device = CanvasDevice.GetSharedDevice();
                device.DeviceLost += OnDeviceLost;
            }
            return device;
        }
    }

    private void OnDeviceLost(CanvasDevice sender, object args)
    {
        recovering = true;
        sender.DeviceLost -= OnDeviceLost;
        Cache.Clear();
    }

    public void Dispose()
    {
        device.DeviceLost -= OnDeviceLost;
        Cache.Clear();
    }
}

/// <summary>
/// One medal drawn into a bitmap: a rim turning in its metal, a bevel lit
/// from below, a domed face with its engraving, the face's landmark or
/// symbol and figure, the grade struck on a tab at the foot, a highlight and
/// a glow. The Mac's art, drawn with Win2D vector shapes; drawn once per
/// medal and kept as a bitmap, never per frame.
/// </summary>
public sealed class MedalRenderer(ICanvasResourceCreator creator)
{
    private static readonly FontWeight Black = new() { Weight = 900 };

    /// <summary>The face's symbol, drawn as simple vector marks until the
    /// full icon table lands with the views.</summary>
    private void Symbol(CanvasDrawingSession session, MedalSymbol symbol, Vector2 centre, float r, Color colour)
    {
        using var pen = new CanvasSolidColorBrush(session, colour);
        var stroke = Math.Max(1.2f, r * 0.16f);
        switch (symbol)
        {
            case MedalSymbol.Flame:
                using (var path = new CanvasPathBuilder(creator))
                {
                    path.BeginFigure(new Vector2(centre.X, centre.Y - r));
                    path.AddCubicBezier(new Vector2(centre.X + r * 0.9f, centre.Y - r * 0.2f),
                                        new Vector2(centre.X + r * 0.55f, centre.Y + r * 0.8f),
                                        centre);
                    path.AddCubicBezier(new Vector2(centre.X - r * 0.55f, centre.Y + r * 0.8f),
                                        new Vector2(centre.X - r * 0.9f, centre.Y - r * 0.2f),
                                        new Vector2(centre.X, centre.Y - r));
                    path.EndFigure(CanvasFigureLoop.Closed);
                    using var geometry = CanvasGeometry.CreatePath(path);
                    session.FillGeometry(geometry, colour);
                }
                break;
            case MedalSymbol.Calendar:
            case MedalSymbol.CalendarCheck:
            case MedalSymbol.Timeline:
                session.DrawRoundedRectangle(centre.X - r * 0.8f, centre.Y - r * 0.9f,
                                             r * 1.6f, r * 1.8f, r * 0.25f, r * 0.25f, pen, stroke);
                session.DrawLine(centre.X - r * 0.8f, centre.Y - r * 0.4f, centre.X + r * 0.8f,
                                 centre.Y - r * 0.4f, pen, stroke);
                session.DrawLine(centre.X - r * 0.4f, centre.Y - r * 1.25f, centre.X - r * 0.4f,
                                 centre.Y - r * 0.7f, pen, stroke);
                session.DrawLine(centre.X + r * 0.4f, centre.Y - r * 1.25f, centre.X + r * 0.4f,
                                 centre.Y - r * 0.7f, pen, stroke);
                break;
            case MedalSymbol.Clock:
            case MedalSymbol.GaugeOpen:
            case MedalSymbol.GaugeDots:
            case MedalSymbol.GaugeNeedle:
                session.DrawCircle(centre, r * 0.85f, pen, stroke);
                session.DrawLine(centre, new Vector2(centre.X, centre.Y - r * 0.55f), pen, stroke);
                if (symbol == MedalSymbol.Clock)
                    session.DrawLine(centre, new Vector2(centre.X + r * 0.45f, centre.Y + r * 0.15f), pen,
                                     stroke);
                break;
            case MedalSymbol.BoltFilled:
            case MedalSymbol.BoltCircle:
            {
                var points = new[]
                {
                    new Vector2(centre.X + r * 0.15f, centre.Y - r), new Vector2(centre.X - r * 0.6f, centre.Y + r * 0.1f),
                    new Vector2(centre.X - r * 0.05f, centre.Y + r * 0.1f), new Vector2(centre.X - r * 0.2f, centre.Y + r),
                    new Vector2(centre.X + r * 0.65f, centre.Y - r * 0.2f),
                    new Vector2(centre.X + r * 0.05f, centre.Y - r * 0.2f),
                };
                using var geometry = CanvasGeometry.CreatePolygon(creator, points);
                session.FillGeometry(geometry, colour);
                if (symbol == MedalSymbol.BoltCircle)
                    session.DrawCircle(centre, r * 1.05f, pen, stroke * 0.7f);
                break;
            }
            case MedalSymbol.Moon:
            case MedalSymbol.MoonZzz:
            {
                using var outer = CanvasGeometry.CreateCircle(creator, centre, r * 0.85f);
                using var bite = CanvasGeometry.CreateCircle(creator,
                    new Vector2(centre.X + r * 0.45f, centre.Y - r * 0.35f), r * 0.7f);
                using var moon = outer.CombineWith(bite, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);
                session.FillGeometry(moon, colour);
                break;
            }
            case MedalSymbol.Folder:
            case MedalSymbol.FolderPlus:
                using (var path = new CanvasPathBuilder(creator))
                {
                    path.BeginFigure(new Vector2(centre.X - r * 0.95f, centre.Y - r * 0.5f));
                    path.AddLine(new Vector2(centre.X - r * 0.2f, centre.Y - r * 0.5f));
                    path.AddLine(new Vector2(centre.X - r * 0.05f, centre.Y - r * 0.85f));
                    path.AddLine(new Vector2(centre.X + r * 0.95f, centre.Y - r * 0.85f));
                    path.AddLine(new Vector2(centre.X + r * 0.95f, centre.Y + r * 0.75f));
                    path.AddLine(new Vector2(centre.X - r * 0.95f, centre.Y + r * 0.75f));
                    path.EndFigure(CanvasFigureLoop.Closed);
                    using var geometry = CanvasGeometry.CreatePath(path);
                    session.FillGeometry(geometry, colour);
                }
                break;
            case MedalSymbol.Cpu:
            case MedalSymbol.CpuFilled:
                session.DrawRoundedRectangle(centre.X - r * 0.65f, centre.Y - r * 0.65f, r * 1.3f, r * 1.3f,
                                             r * 0.15f, r * 0.15f, pen, stroke);
                session.DrawRoundedRectangle(centre.X - r * 0.3f, centre.Y - r * 0.3f, r * 0.6f, r * 0.6f,
                                             r * 0.08f, r * 0.08f, pen, stroke);
                for (var i = -1; i <= 1; i++)
                {
                    session.DrawLine(new Vector2(centre.X + i * r * 0.4f, centre.Y - r * 0.95f),
                                     new Vector2(centre.X + i * r * 0.4f, centre.Y - r * 0.65f), pen,
                                     stroke * 0.8f);
                    session.DrawLine(new Vector2(centre.X + i * r * 0.4f, centre.Y + r * 0.65f),
                                     new Vector2(centre.X + i * r * 0.4f, centre.Y + r * 0.95f), pen,
                                     stroke * 0.8f);
                }
                break;
            case MedalSymbol.Sparkle:
            case MedalSymbol.CheckSeal:
                session.DrawCircle(centre, r * 0.8f, pen, stroke);
                session.DrawLine(new Vector2(centre.X - r * 0.35f, centre.Y),
                                 new Vector2(centre.X - r * 0.05f, centre.Y + r * 0.35f), pen, stroke);
                session.DrawLine(new Vector2(centre.X - r * 0.05f, centre.Y + r * 0.35f),
                                 new Vector2(centre.X + r * 0.45f, centre.Y - r * 0.35f), pen, stroke);
                break;
            case MedalSymbol.Hammer:
                session.DrawRectangle(centre.X - r * 0.75f, centre.Y - r * 0.9f, r * 1.2f, r * 0.5f, pen,
                                      stroke);
                session.DrawLine(new Vector2(centre.X + r * 0.05f, centre.Y - r * 0.4f),
                                 new Vector2(centre.X + r * 0.35f, centre.Y + r * 0.9f), pen, stroke * 1.3f);
                break;
            case MedalSymbol.Cake:
                session.FillRectangle(centre.X - r * 0.9f, centre.Y - r * 0.1f, r * 1.8f, r * 0.9f, colour);
                session.DrawLine(new Vector2(centre.X - r * 0.6f, centre.Y - r * 0.1f),
                                 new Vector2(centre.X - r * 0.6f, centre.Y - r * 0.8f), pen, stroke);
                session.DrawLine(new Vector2(centre.X, centre.Y - r * 0.1f),
                                 new Vector2(centre.X, centre.Y - r * 0.95f), pen, stroke);
                session.DrawLine(new Vector2(centre.X + r * 0.6f, centre.Y - r * 0.1f),
                                 new Vector2(centre.X + r * 0.6f, centre.Y - r * 0.8f), pen, stroke);
                break;
            case MedalSymbol.Hare:
                session.DrawEllipse(centre.X, centre.Y + r * 0.35f, r * 0.8f, r * 0.55f, pen, stroke);
                session.DrawEllipse(centre.X - r * 0.25f, centre.Y - r * 0.55f, r * 0.15f, r * 0.55f, pen,
                                    stroke);
                session.DrawEllipse(centre.X + r * 0.15f, centre.Y - r * 0.55f, r * 0.15f, r * 0.55f, pen,
                                    stroke);
                break;
            case MedalSymbol.Flask:
                session.DrawLine(new Vector2(centre.X - r * 0.35f, centre.Y - r * 0.9f),
                                 new Vector2(centre.X - r * 0.35f, centre.Y - r * 0.2f), pen, stroke);
                session.DrawLine(new Vector2(centre.X + r * 0.35f, centre.Y - r * 0.9f),
                                 new Vector2(centre.X + r * 0.35f, centre.Y - r * 0.2f), pen, stroke);
                using (var path = new CanvasPathBuilder(creator))
                {
                    path.BeginFigure(new Vector2(centre.X - r * 0.35f, centre.Y - r * 0.2f));
                    path.AddLine(new Vector2(centre.X - r * 0.85f, centre.Y + r * 0.85f));
                    path.AddLine(new Vector2(centre.X + r * 0.85f, centre.Y + r * 0.85f));
                    path.AddLine(new Vector2(centre.X + r * 0.35f, centre.Y - r * 0.2f));
                    path.EndFigure(CanvasFigureLoop.Closed);
                    using var geometry = CanvasGeometry.CreatePath(path);
                    session.FillGeometry(geometry, colour);
                }
                break;
            case MedalSymbol.Question:
                session.DrawCircle(centre, r * 0.95f, pen, stroke);
                session.DrawText("?", centre.X, centre.Y, colour,
                                 new CanvasTextFormat
                                 {
                                     FontSize = r * 1.5f, FontWeight = Black,
                                     HorizontalAlignment = CanvasHorizontalAlignment.Center,
                                     VerticalAlignment = CanvasVerticalAlignment.Center,
                                 });
                break;
            default:
                // A neutral mark until the icon table lands; the label does
                // the reading.
                session.DrawCircle(centre, r * 0.5f, pen, stroke);
                session.DrawCircle(centre, r * 0.18f, pen, stroke * 0.6f);
                break;
        }
    }

    /// <summary>
    /// Draws one medal at <paramref name="size"/> points into a target of
    /// <c>size × (1 + 2 × bleed)</c>, with its shadow and glow given room.
    /// </summary>
    public CanvasRenderTarget Render(MedalForm form, Metal? metal, MedalFace face, double size,
                                     bool secret = false, float dpi = 96)
    {
        var bleed = size * 0.3;
        var side = size + 2 * bleed;
        var pixels = (float)Math.Ceiling(side * dpi / 96.0);
        var target = new CanvasRenderTarget(creator, pixels, pixels, dpi);
        using var session = target.CreateDrawingSession();
        session.Units = CanvasUnits.Dips;
        session.Clear(Color.FromArgb(0, 0, 0, 0));

        var centre = new Vector2((float)side / 2, (float)side / 2);
        var r = (float)(size / 2);
        var palette = MetalPalette.Of(metal, face.Stone);
        var earned = metal is not null;

        using var outline = OutlineGeometry(centre, r, form);

        // Glow, for a metal that gives off light, and a soft shadow under it.
        if (palette.Glow is MedalColor glow)
            FillRadial(session, centre, r * 1.6f, WithAlpha(glow, 0.45), WithAlpha(glow, 0));
        FillRadial(session, new Vector2(centre.X, centre.Y + r * 0.9f), r * 0.9f,
                   Color.FromArgb(90, 0, 0, 0), Color.FromArgb(0, 0, 0, 0));

        // Rim: the metal turning around the edge, as wedges sampled from the
        // Mac's eight-stop gradient, clipped by the outline.
        using (session.CreateLayer(1, outline))
        {
            var stops = new[]
            {
                palette.Light, palette.Mid, palette.Dark, palette.Mid, palette.Highlight, palette.Mid,
                palette.Dark, palette.Light,
            };
            const int wedges = 24;
            var start = -35.0 * Math.PI / 180;
            for (var i = 0; i < wedges; i++)
            {
                var a0 = start + i * 2 * Math.PI / wedges;
                var a1 = start + (i + 1) * 2 * Math.PI / wedges;
                var mid = start + (i + 0.5) * 2 * Math.PI / wedges;
                var sampled = SampleStops(stops, (mid - start) / (2 * Math.PI) * 2);
                var points = new[]
                {
                    centre,
                    new Vector2(centre.X + r * 1.05f * (float)Math.Cos(a0),
                                centre.Y + r * 1.05f * (float)Math.Sin(a0)),
                    new Vector2(centre.X + r * 1.05f * (float)Math.Cos((a0 + a1) / 2),
                                centre.Y + r * 1.05f * (float)Math.Sin((a0 + a1) / 2)),
                    new Vector2(centre.X + r * 1.05f * (float)Math.Cos(a1),
                                centre.Y + r * 1.05f * (float)Math.Sin(a1)),
                };
                using var wedge = CanvasGeometry.CreatePolygon(creator, points);
                session.FillGeometry(wedge, ToColor(sampled));
            }
        }

        // Bevel, lit from below, so the face reads as raised.
        using (session.CreateLayer(1, outline))
        using (var bevel = new CanvasLinearGradientBrush(creator,
                   new[]
                   {
                       new CanvasGradientStop(0, ToColor(palette.Dark)),
                       new CanvasGradientStop(0.5f, ToColor(palette.Mid)),
                       new CanvasGradientStop(1, ToColor(palette.Light)),
                   })
               {
                   StartPoint = centre + new Vector2(-r, -r),
                   EndPoint = centre + new Vector2(r, r),
               })
        using (var bevelOutline = OutlineGeometry(centre, r - (float)(size * 0.055), form))
        {
            session.FillGeometry(bevelOutline, bevel);
        }

        // Face: a dome sunk into the rim, brightest toward the light.
        using (session.CreateLayer(1, outline))
        using (var dome = new CanvasRadialGradientBrush(creator,
                   new[]
                   {
                       new CanvasGradientStop(0, ToColor(palette.Light)),
                       new CanvasGradientStop(0.55f, ToColor(palette.Mid)),
                       new CanvasGradientStop(1, ToColor(palette.Dark)),
                   })
               {
                   Center = centre + new Vector2(-r * 0.15f, -r * 0.22f),
                   RadiusX = (float)(size * 0.9),
                   RadiusY = (float)(size * 0.9),
               })
        using (var faceOutline = OutlineGeometry(centre, r - (float)(size * 0.095), form))
        {
            session.FillGeometry(faceOutline, dome);
        }

        // An engraved ring inside the face.
        using (var ring = OutlineGeometry(centre, r - (float)(size * 0.15), form))
        using (var darkPen = new CanvasSolidColorBrush(session, Alpha(ToColor(palette.Dark), 0.55f)))
        using (var lightPen = new CanvasSolidColorBrush(session,
                   Alpha(ToColor(palette.Highlight), 0.45f)))
        {
            session.DrawGeometry(ring, darkPen, Math.Max(0.75f, (float)size * 0.012f));
            session.DrawGeometry(ring, lightPen, Math.Max(0.5f, (float)size * 0.008f));
        }

        // The face's art and figure.
        var engraving = ToColor(palette.Engraving);
        var label = secret && !earned ? null : face.Label;
        var hasLandmark = face.LandmarkArt is not null && !(secret && !earned);
        if (hasLandmark)
        {
            var artSize = (float)(size * (label is null ? 0.42 : 0.33));
            using var art = LandmarkGeometry(LandmarkSilhouettes.Build(face.LandmarkArt!.Silhouette),
                                             new Vector2(centre.X, centre.Y - (float)(size * 0.02)), artSize);
            session.FillGeometry(art, engraving);
        }
        else
        {
            var symbolR = (float)(size * (label is null ? 0.17 : 0.11));
            Symbol(session, secret && !earned ? MedalSymbol.Question : face.Symbol,
                   new Vector2(centre.X, centre.Y - (float)(size * (label is null ? 0.02 : 0.08))),
                   symbolR, engraving);
        }
        if (label is not null)
        {
            session.DrawText(label, centre.X, (float)(centre.Y + size * 0.16), engraving,
                new CanvasTextFormat
                {
                    FontSize = (float)(size * (label.Length > 3 ? 0.17 : 0.21)),
                    FontWeight = Black,
                    HorizontalAlignment = CanvasHorizontalAlignment.Center,
                    VerticalAlignment = CanvasVerticalAlignment.Center,
                    WordWrapping = CanvasWordWrapping.NoWrap,
                });
        }

        // The grade, struck on a tab across the foot of the rim.
        if (face.Grade is int grade && size >= 44 && !(secret && !earned))
        {
            var drop = (float)(size * 0.355);
            var half = (float)(size * 0.16);
            var tabCentre = new Vector2(centre.X, centre.Y + drop);
            using (var plate = new CanvasLinearGradientBrush(creator,
                       new[]
                       {
                           new CanvasGradientStop(0, ToColor(palette.Mid)),
                           new CanvasGradientStop(1, ToColor(palette.Dark)),
                       })
                   {
                       StartPoint = tabCentre + new Vector2(0, -half * 0.5f),
                       EndPoint = tabCentre + new Vector2(0, half * 0.5f),
                   })
            using (var platePen = new CanvasSolidColorBrush(session,
                       Alpha(ToColor(palette.Light), 0.85f)))
            {
                session.FillRoundedRectangle(tabCentre.X - half, tabCentre.Y - half * 0.45f,
                                             half * 2, half * 0.9f, half * 0.45f, half * 0.45f, plate);
                session.DrawRoundedRectangle(tabCentre.X - half, tabCentre.Y - half * 0.45f,
                                             half * 2, half * 0.9f, half * 0.45f, half * 0.45f,
                                             platePen, Math.Max(0.75f, (float)size * 0.014f));
            }
            session.DrawText(MetalExtensions.Numeral(grade), tabCentre.X, tabCentre.Y + 0.5f,
                ToColor(palette.Highlight),
                new CanvasTextFormat
                {
                    FontSize = (float)(size * 0.13), FontWeight = Black, FontFamily = "Georgia",
                    HorizontalAlignment = CanvasHorizontalAlignment.Center,
                    VerticalAlignment = CanvasVerticalAlignment.Center,
                });
        }

        // Highlight: a soft reflection where the light falls.
        if (earned)
        {
            using (session.CreateLayer(1, outline))
            using (var shine = new CanvasRadialGradientBrush(creator,
                       new[]
                       {
                           new CanvasGradientStop(0, Color.FromArgb(100, 255, 255, 255)),
                           new CanvasGradientStop(1, Color.FromArgb(0, 255, 255, 255)),
                       })
                   {
                       Center = centre + new Vector2(-r * 0.42f, -r * 0.62f),
                       RadiusX = r * 0.62f,
                       RadiusY = r * 0.42f,
                   })
            {
                session.FillEllipse(centre + new Vector2(-r * 0.42f, -r * 0.62f), r * 0.48f, r * 0.3f,
                                    shine);
            }
        }

        return target;
    }

    /// <summary>The outline at radius r, in the drawing's coordinates.</summary>
    private CanvasGeometry OutlineGeometry(Vector2 centre, float r, MedalForm form)
    {
        var parts = new List<CanvasGeometry>();
        foreach (var path in MedalForms.Outline(form))
            parts.Add(PathGeometry(path));
        var union = parts[0];
        for (var i = 1; i < parts.Count; i++)
            union = union.CombineWith(parts[i], Matrix3x2.Identity, CanvasGeometryCombine.Union);
        var scale = Math.Max(0.0001f, r * 2);
        return union.Transform(Matrix3x2.CreateScale(scale, scale) *
                               Matrix3x2.CreateTranslation(centre.X - r, centre.Y - r));
    }

    private CanvasGeometry PathGeometry(MedalPath path)
    {
        using var builder = new CanvasPathBuilder(creator);
        foreach (var verb in path.Verbs)
        {
            switch (verb)
            {
                case MoveTo m:
                    builder.BeginFigure((float)m.X, (float)m.Y);
                    break;
                case LineTo l:
                    builder.AddLine((float)l.X, (float)l.Y);
                    break;
                case QuadraticTo q:
                    builder.AddQuadraticBezier(new Vector2((float)q.ControlX, (float)q.ControlY),
                                               new Vector2((float)q.X, (float)q.Y));
                    break;
                case CubicTo c:
                    builder.AddCubicBezier(new Vector2((float)c.Control1X, (float)c.Control1Y),
                                           new Vector2((float)c.Control2X, (float)c.Control2Y),
                                           new Vector2((float)c.X, (float)c.Y));
                    break;
                case ClosePath:
                    builder.EndFigure(CanvasFigureLoop.Closed);
                    break;
            }
        }
        return CanvasGeometry.CreatePath(builder);
    }

    /// <summary>A landmark fitted into a box of <paramref name="size"/>
    /// points: its filled parts unioned, its details drawn over it (the
    /// cut-out details are painted as engraved lines for now).</summary>
    private CanvasGeometry LandmarkGeometry(LandmarkDrawing drawing, Vector2 centre, float size)
    {
        var width = drawing.Aspect > 1 ? size : size * (float)drawing.Aspect;
        var height = drawing.Aspect > 1 ? size / (float)drawing.Aspect : size;
        var left = centre.X - width / 2;
        var top = centre.Y - height / 2;
        var fit = Matrix3x2.CreateScale(width, height) * Matrix3x2.CreateTranslation(left, top);
        var parts = new List<CanvasGeometry>();
        foreach (var path in drawing.Filled)
            parts.Add(PathGeometry(path).Transform(fit));
        foreach (var (path, lineWidth) in drawing.Stroked)
            parts.Add(StrokeAsArea(path, lineWidth, fit));
        if (parts.Count == 0)
            return CanvasGeometry.CreateRectangle(creator, left, top, width, height);
        var union = parts[0];
        for (var i = 1; i < parts.Count; i++)
            union = union.CombineWith(parts[i], Matrix3x2.Identity, CanvasGeometryCombine.Union);
        return union;
    }

    /// <summary>A stroked line turned into an area: a thin rectangle along
    /// each segment, so the art keeps its slender parts in one geometry.
    /// </summary>
    private CanvasGeometry StrokeAsArea(MedalPath path, double lineWidth, Matrix3x2 fit)
    {
        var halfWidth = (float)(lineWidth * Math.Max(fit.M11, fit.M22) * 0.5);
        var points = path.Verbs.OfType<PathVerb>().OfType<LineTo>().ToList();
        var pieces = new List<CanvasGeometry>();
        Vector2? previous = path.Verbs.FirstOrDefault() is MoveTo m
            ? Vector2.Transform(new Vector2((float)m.X, (float)m.Y), fit)
            : null;
        foreach (var line in points)
        {
            var next = Vector2.Transform(new Vector2((float)line.X, (float)line.Y), fit);
            if (previous is Vector2 from)
            {
                var direction = next - from;
                var length = direction.Length();
                if (length > 0.0001f)
                {
                    var normal = Vector2.Normalize(new Vector2(-direction.Y, direction.X)) * halfWidth;
                    pieces.Add(CanvasGeometry.CreatePolygon(creator,
                        new[] { from + normal, next + normal, next - normal, from - normal }));
                }
            }
            previous = next;
        }
        if (pieces.Count == 0)
            return CanvasGeometry.CreateRectangle(creator, 0, 0, 0, 0);
        var union = pieces[0];
        for (var i = 1; i < pieces.Count; i++)
            union = union.CombineWith(pieces[i], Matrix3x2.Identity, CanvasGeometryCombine.Union);
        return union;
    }

    private static MedalColor SampleStops(MedalColor[] stops, double t)
    {
        t = ((t % 1) + 1) % 1;
        var scaled = t * stops.Length;
        var index = (int)Math.Floor(scaled) % stops.Length;
        var next = (index + 1) % stops.Length;
        var mix = (float)(scaled - Math.Floor(scaled));
        var a = stops[index];
        var b = stops[next];
        return new MedalColor(
            (byte)(a.Red + (b.Red - a.Red) * mix),
            (byte)(a.Green + (b.Green - a.Green) * mix),
            (byte)(a.Blue + (b.Blue - a.Blue) * mix));
    }

    private static void FillRadial(CanvasDrawingSession session, Vector2 centre, float radius, Color inner,
                                   Color outer)
    {
        using var brush = new CanvasRadialGradientBrush(session,
            new[] { new CanvasGradientStop(0, inner), new CanvasGradientStop(1, outer) })
        {
            Center = centre, RadiusX = radius, RadiusY = radius,
        };
        session.FillCircle(centre, radius, brush);
    }

    private static Color ToColor(MedalColor colour) =>
        Color.FromArgb(255, colour.Red, colour.Green, colour.Blue);

    private static Color WithAlpha(MedalColor colour, double alpha) =>
        Color.FromArgb((byte)(alpha * 255), colour.Red, colour.Green, colour.Blue);

    private static Color Alpha(Color colour, float alpha) =>
        Color.FromArgb((byte)(Math.Clamp(alpha, 0, 1) * 255), colour.R, colour.G, colour.B);
}

/// <summary>
/// The medal sheets: the ten forms in gold, every metal and the unearned
/// iron, every landmark, and a row of faces, drawn offscreen to PNG so the
/// art can be looked at without building the shelves first.
/// </summary>
public static class MedalSheet
{
    public static async Task<IReadOnlyList<string>> RenderAsync(CanvasDevice device, string directory)
    {
        Directory.CreateDirectory(directory);
        var renderer = new MedalRenderer(device);
        var written = new List<string>();

        written.Add(await Sheet(device, renderer, "medal-sheet-forms.png", directory,
            Enum.GetValues<MedalForm>()
                .Select(form => (form, (Metal?)Metal.Gold, new MedalFace(MedalSymbol.Flame, "1M")))
                .ToArray()));

        written.Add(await Sheet(device, renderer, "medal-sheet-metals.png", directory,
            Enum.GetValues<Metal>().Cast<Metal?>()
                .Append(null)
                .Select(metal => (MedalForm.Coin, metal, new MedalFace(MedalSymbol.Flame, "1M")))
                .ToArray()));

        written.Add(await Sheet(device, renderer, "medal-sheet-landmarks.png", directory,
            Landmark.All
                .Select(landmark => (MedalForm.Plaque, (Metal?)Metal.Gold,
                    MedalFace.From(new AchievementBadge(AchievementKind.Landmark,
                        landmark.Tokens.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        Metal.Gold, null, null, landmark.Name, "Landmark", false, landmark.Tokens))))
                .ToArray()));

        written.Add(await Sheet(device, renderer, "medal-sheet-faces.png", directory,
        [
            (MedalForm.Shield, (Metal?)Metal.Gold, Face(AchievementKind.Streak, "30", 30, 2)),
            (MedalForm.Diamond, (Metal?)Metal.Silver, Face(AchievementKind.Sessions, "1K", 1_000)),
            (MedalForm.Seal, (Metal?)Metal.Gold, Face(AchievementKind.Monthly, "2026-11")),
            (MedalForm.Rosette, (Metal?)Metal.Ember, Face(AchievementKind.ProvidersInADay, "2")),
            (MedalForm.Hexagon, (Metal?)Metal.Diamond, Face(AchievementKind.CacheMaster, "1MO", 30)),
            (MedalForm.Sunburst, (Metal?)Metal.Platinum, Face(AchievementKind.YearOfBuilding, "2026")),
            (MedalForm.Octagon, (Metal?)Metal.Gold, Face(AchievementKind.SteadyHand, "2W", 2)),
            (MedalForm.Disc, (Metal?)null, Face(AchievementKind.LifetimeTokens, "1M", 1_000_000)),
        ]));

        return written;
    }

    private static MedalFace Face(AchievementKind kind, string? tier = "1", long? threshold = null,
                                  int? grade = null) =>
        MedalFace.From(new AchievementBadge(kind, tier, Metal.Gold, grade, null, "Title", "Requirement",
                                            false, threshold));

    private static async Task<string> Sheet(CanvasDevice device, MedalRenderer renderer, string name,
                                            string directory,
                                            IReadOnlyList<(MedalForm Form, Metal? Metal, MedalFace Face)> medals)
    {
        const float cell = 140;
        const float pad = 14;
        var columns = 6;
        var rows = (int)Math.Ceiling(medals.Count / (double)columns);
        var width = columns * (cell + pad) + pad;
        var height = rows * (cell + pad) + pad;
        using var sheet = new CanvasRenderTarget(device, width, height, 96);
        using (var session = sheet.CreateDrawingSession())
        {
            session.Clear(Color.FromArgb(255, 24, 24, 28));
            for (var i = 0; i < medals.Count; i++)
            {
                var (form, metal, face) = medals[i];
                using var target = renderer.Render(form, metal, face, cell * 0.8);
                var x = pad + (i % columns) * (cell + pad);
                var y = pad + (i / columns) * (cell + pad);
                session.DrawImage(target, x, y);
            }
        }
        var path = Path.Combine(directory, name);
        await sheet.SaveAsync(path, CanvasBitmapFileFormat.Png);
        return path;
    }
}
