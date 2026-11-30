// SPDX-License-Identifier: LicenseRef-QuotaBar-Service-Artwork
// This file is EXCLUDED from the MIT license. See LICENSE-SCOPE.md.
// It reproduces the QuotaBar service indicator artwork (service-*.svg in akiRAM2/QuotaBar) as WPF drawings.
// Third-party service names and marks remain with their owners.
using System.Windows;
using System.Windows.Media;
using QuotaBar.Core;
using QuotaBar.UI;

namespace QuotaBar.Artwork;

/// <summary>
/// Unofficial redrawn service indicators (same artwork as the macOS QuotaBar SVGs), as WPF drawings.
/// </summary>
public static class ServiceArtwork
{
    private static readonly Dictionary<Provider, DrawingImage> Cache = [];

    public static DrawingImage Icon(Provider provider)
    {
        if (Cache.TryGetValue(provider, out var image)) return image;
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 128, 128))));
        switch (provider)
        {
            case Provider.Codex: Codex(group); break;
            case Provider.Claude: Claude(group); break;
            default: Antigravity(group); break;
        }
        image = new DrawingImage(group);
        image.Freeze();
        Cache[provider] = image;
        return image;
    }

    private static GradientStopCollection Stops(params (string color, double offset, double opacity)[] stops)
    {
        var collection = new GradientStopCollection();
        foreach (var (color, offset, opacity) in stops)
        {
            var c = QuotaStyle.Hex(color);
            collection.Add(new GradientStop(Color.FromArgb((byte)Math.Round(255 * opacity), c.R, c.G, c.B), offset));
        }
        return collection;
    }

    private static void Codex(DrawingGroup group)
    {
        var tile = new LinearGradientBrush(Stops(("#fff", 0, 1), ("#f2f5fb", 1, 1)), new Point(0, 0), new Point(0, 1));
        group.Children.Add(new GeometryDrawing(tile, new Pen(QuotaStyle.Brush(QuotaStyle.Hex("#e2e6ef")), 1),
            new RectangleGeometry(new Rect(4, 4, 120, 120), 26, 26)));
        var cloud = new LinearGradientBrush(Stops(("#778eff", 0, 1), ("#3558f5", .42, 1), ("#2238e9", 1, 1)), new Point(.3, 0), new Point(.65, 1));
        group.Children.Add(new GeometryDrawing(cloud, new Pen(QuotaStyle.Brush(QuotaStyle.Hex("#627aff")), 1.2),
            Geometry.Parse("M28 44C30 29 44 21 57 25C62 26 66 29 69 33C83 28 97 35 99 49C111 55 114 71 105 81C109 96 96 108 82 105C72 117 54 114 47 105C32 109 19 98 23 84C11 74 14 53 28 44Z")));
        var pen = new Pen(Brushes.White, 7) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        group.Children.Add(new GeometryDrawing(null, pen, Geometry.Parse("M39 78H56M84 52L72 65L84 78")));
    }

    private static void Claude(DrawingGroup group)
    {
        group.Children.Add(new GeometryDrawing(QuotaStyle.Brush(QuotaStyle.Hex("#d47756")), null,
            new RectangleGeometry(new Rect(4, 4, 120, 120), 26, 26)));
        const string points = "60.25,21.16 65.54,20.03 68.39,22.23 67.86,50.54 83.73,23.55 89.05,25.42 90.48,28.86 74.24,54.45 99.22,41.13 102.65,45.15 102.01,48.64 77.69,61.09 108.83,60.08 109.97,65.61 107.76,68.60 77.46,67.86 102.66,80.41 101.24,85.50 97.99,86.93 74.07,73.73 89.81,100.86 85.60,104.62 81.90,104.20 67.39,77.58 67.00,106.90 61.70,107.94 58.88,105.69 59.91,77.39 44.71,103.55 39.49,101.74 38.12,98.34 53.76,73.55 29.18,87.49 25.69,83.52 26.26,80.02 50.36,67.15 19.11,67.14 18.06,61.59 20.33,58.64 50.61,59.91 26.25,45.59 27.94,40.58 31.26,39.33 54.45,53.76 40.04,27.10 44.27,23.55 47.89,24.13 61.09,50.31";
        var pts = points.Split(' ');
        group.Children.Add(new GeometryDrawing(QuotaStyle.Brush(QuotaStyle.Hex("#fff5ed")), null,
            Geometry.Parse("M" + pts[0] + " L" + string.Join(" ", pts.Skip(1)) + " Z")));
    }

    private static void Antigravity(DrawingGroup group)
    {
        var shape = Geometry.Parse("M11 106C25 93 29 73 35 53C41 31 46 12 63 10C80 8 88 27 94 48C101 73 104 92 118 105C123 110 117 114 112 112C97 108 89 93 82 78C76 65 70 59 63 59C55 59 48 66 42 79C35 94 28 106 16 112C9 115 5 111 11 106Z");
        var arch = new LinearGradientBrush(Stops(("#ff7045", 0, 1), ("#e4b743", .18, 1), ("#4cbe8e", .38, 1), ("#358cef", .64, 1), ("#2786fb", 1, 1)),
            new Point(0, 0), new Point(0, 1));
        group.Children.Add(new GeometryDrawing(arch, null, shape));
        var violet = new RadialGradientBrush(Stops(("#ce5fce", 0, .9), ("#765ef5", 1, 0)))
        { Center = new Point(.89, .25), GradientOrigin = new Point(.89, .25), RadiusX = .6, RadiusY = .6 };
        group.Children.Add(new GeometryDrawing(violet, null, shape));
    }
}
