// lang.py: only Lang.T texts
// The map of where photos were taken: the sums that turn a place into a spot on a map made of square pictures (the
// way OpenStreetMap's map is cut up), photos close together on screen gathered into one pin, the part of the map that
// fits them all, and which map pictures are kept on this PC. Drawing it is Views/MapView.cs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Kudupix.Core
{
    /// <summary>A pin on the map: one or more photos taken close together (at this zoom).</summary>
    public sealed class MapPin
    {
        /// <summary>Where the pin is drawn, in map pixels at the pin's zoom.</summary>
        public double X { get; set; }
        public double Y { get; set; }
        /// <summary>The photos and videos it stands for, newest first.</summary>
        public List<MediaItem> Items { get; } = new List<MediaItem>();
        /// <summary>The square around their places (for showing them in the grid).</summary>
        public PlaceBox Box { get; set; }
        /// <summary>The same pin keeps the same key while the zoom stays.</summary>
        public string Key { get; set; }
    }

    /// <summary>A part of the world, from south-west to north-east.</summary>
    public sealed class PlaceBox
    {
        public double South { get; set; }
        public double West { get; set; }
        public double North { get; set; }
        public double East { get; set; }

        /// <summary>True when a photo's place is inside (edges included).</summary>
        public bool Holds(MediaItem item) =>
            item != null && item.HasPlace &&
            item.Latitude.Value >= South && item.Latitude.Value <= North &&
            item.Longitude.Value >= West && item.Longitude.Value <= East;

        /// <summary>The smallest box around these photos' places (null when none has one).</summary>
        public static PlaceBox Around(IEnumerable<MediaItem> items)
        {
            PlaceBox box = null;
            foreach (var i in items.Where(i => i.HasPlace))
            {
                double la = i.Latitude.Value, lo = i.Longitude.Value;
                if (box == null) box = new PlaceBox { South = la, North = la, West = lo, East = lo };
                else
                {
                    box.South = Math.Min(box.South, la);
                    box.North = Math.Max(box.North, la);
                    box.West = Math.Min(box.West, lo);
                    box.East = Math.Max(box.East, lo);
                }
            }
            return box;
        }

        /// <summary>The box as text, to name a part of the library ("south,west,north,east").</summary>
        public override string ToString() => string.Join(",", new[] { South, West, North, East }.Select(v => v.ToString("0.######", CultureInfo.InvariantCulture)));

        /// <summary>A box from its text, or null when it isn't one.</summary>
        public static PlaceBox Parse(string text)
        {
            var parts = (text ?? string.Empty).Split(',');
            if (parts.Length != 4) return null;
            var v = new double[4];
            for (var i = 0; i < 4; i++)
                if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || double.IsNaN(v[i])) return null;
            if (v[0] > v[2] || v[1] > v[3]) return null;
            return new PlaceBox { South = v[0], West = v[1], North = v[2], East = v[3] };
        }
    }

    public static class PhotoMap
    {
        /// <summary>The size of one map picture, in pixels.</summary>
        public const int TileSize = 256;
        /// <summary>The widest view: the whole world in a few pictures.</summary>
        public const int MinZoom = 2;
        /// <summary>The closest view: streets and houses (OpenStreetMap draws up to 19; 17 is plenty for photos).</summary>
        public const int MaxZoom = 17;
        /// <summary>How far north and south the map goes (it is square, so the poles are left out).</summary>
        public const double MaxLatitude = 85.05112878;
        /// <summary>Photos whose pins would be closer than this on screen share one pin.</summary>
        public const double PinSpacing = 60;
        /// <summary>How long a map picture kept on this PC is used before it is fetched again.</summary>
        public static readonly TimeSpan KeepTiles = TimeSpan.FromDays(30);
        /// <summary>Where OpenStreetMap's map pictures come from.</summary>
        public const string TileServer = "https://tile.openstreetmap.org/";
        /// <summary>The credit OpenStreetMap asks for, shown on the map.</summary>
        public const string Credit = "© OpenStreetMap contributors";

        /// <summary>The width (and height) of the whole world in map pixels at a zoom.</summary>
        public static double WorldSize(int zoom) => TileSize * Math.Pow(2, zoom);

        /// <summary>A place as map pixels at a zoom (0,0 is the north-west corner of the world).</summary>
        public static (double X, double Y) ToPixels(double latitude, double longitude, int zoom)
        {
            var size = WorldSize(zoom);
            var lat = Math.Max(-MaxLatitude, Math.Min(MaxLatitude, latitude)) * Math.PI / 180;
            var x = (longitude + 180) / 360 * size;
            var y = (1 - Math.Log(Math.Tan(lat) + 1 / Math.Cos(lat)) / Math.PI) / 2 * size;
            return (x, y);
        }

        /// <summary>Map pixels at a zoom back to a place.</summary>
        public static (double Latitude, double Longitude) ToPlace(double x, double y, int zoom)
        {
            var size = WorldSize(zoom);
            var longitude = x / size * 360 - 180;
            var n = Math.PI - 2 * Math.PI * y / size;
            var latitude = 180 / Math.PI * Math.Atan(Math.Sinh(n));
            return (latitude, longitude);
        }

        /// <summary>
        /// The zoom and middle (in map pixels at that zoom) that show every one of these photos in a view of this size,
        /// with a margin; the whole world when none has a place.
        /// </summary>
        public static (int Zoom, double X, double Y) Fit(IEnumerable<MediaItem> items, double width, double height, double margin = 50)
        {
            var box = PlaceBox.Around(items);
            if (box == null)
            {
                var size = WorldSize(MinZoom);
                return (MinZoom, size / 2, size / 2);
            }
            var w = Math.Max(1, width - 2 * margin);
            var h = Math.Max(1, height - 2 * margin);
            for (var z = MaxZoom; z > MinZoom; z--)
            {
                var a = ToPixels(box.North, box.West, z);
                var b = ToPixels(box.South, box.East, z);
                if (b.X - a.X <= w && b.Y - a.Y <= h)
                    return (Math.Min(z, 15), (a.X + b.X) / 2, (a.Y + b.Y) / 2);
            }
            var a2 = ToPixels(box.North, box.West, MinZoom);
            var b2 = ToPixels(box.South, box.East, MinZoom);
            return (MinZoom, (a2.X + b2.X) / 2, (a2.Y + b2.Y) / 2);
        }

        /// <summary>
        /// The pins at a zoom: photos are put into squares of <see cref="PinSpacing"/> map pixels and each square that has
        /// any becomes one pin, drawn at the average of their places. Squares never change while the zoom stays, so
        /// moving the map doesn't move photos from pin to pin.
        /// </summary>
        public static List<MapPin> Pins(IEnumerable<MediaItem> items, int zoom)
        {
            var squares = new Dictionary<(long, long), List<(MediaItem Item, double X, double Y)>>();
            foreach (var i in items.Where(i => i.HasPlace))
            {
                var p = ToPixels(i.Latitude.Value, i.Longitude.Value, zoom);
                var key = ((long)Math.Floor(p.X / PinSpacing), (long)Math.Floor(p.Y / PinSpacing));
                if (!squares.TryGetValue(key, out var list)) squares[key] = list = new List<(MediaItem, double, double)>();
                list.Add((i, p.X, p.Y));
            }
            var pins = new List<MapPin>();
            foreach (var s in squares)
            {
                var pin = new MapPin
                {
                    X = s.Value.Average(v => v.X),
                    Y = s.Value.Average(v => v.Y),
                    Key = zoom + ":" + s.Key.Item1 + ":" + s.Key.Item2,
                };
                pin.Items.AddRange(s.Value.Select(v => v.Item).OrderByDescending(i => i.When).ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase));
                pin.Box = PlaceBox.Around(pin.Items);
                pins.Add(pin);
            }
            // The biggest pins are drawn last, on top.
            return pins.OrderBy(p => p.Items.Count).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();
        }

        /// <summary>The map pictures (column, row) that cover a view, with the view's middle in map pixels.</summary>
        public static List<(int X, int Y)> TilesFor(int zoom, double middleX, double middleY, double width, double height)
        {
            var count = 1 << zoom;
            var left = middleX - width / 2;
            var top = middleY - height / 2;
            var x0 = Math.Max(0, (int)Math.Floor(left / TileSize));
            var y0 = Math.Max(0, (int)Math.Floor(top / TileSize));
            var x1 = Math.Min(count - 1, (int)Math.Floor((left + width) / TileSize));
            var y1 = Math.Min(count - 1, (int)Math.Floor((top + height) / TileSize));
            var list = new List<(int, int)>();
            // From the middle outwards, so the middle of the view comes first.
            for (var y = y0; y <= y1; y++)
                for (var x = x0; x <= x1; x++)
                    list.Add((x, y));
            double cx = middleX / TileSize - 0.5, cy = middleY / TileSize - 0.5;
            return list.OrderBy(t => (t.Item1 - cx) * (t.Item1 - cx) + (t.Item2 - cy) * (t.Item2 - cy)).ToList();
        }

        /// <summary>
        /// Keeps the view's middle where the map has something to show: the world doesn't scroll away, and when it is
        /// smaller than the view it stays in the middle.
        /// </summary>
        public static (double X, double Y) Clamp(int zoom, double middleX, double middleY, double width, double height)
        {
            var size = WorldSize(zoom);
            double Keep(double v, double view) => size <= view ? size / 2 : Math.Max(view / 2, Math.Min(size - view / 2, v));
            return (Keep(middleX, width), Keep(middleY, height));
        }

        /// <summary>The address of one map picture.</summary>
        public static string TileUrl(int zoom, int x, int y) =>
            string.Format(CultureInfo.InvariantCulture, "{0}{1}/{2}/{3}.png", TileServer, zoom, x, y);

        /// <summary>Where a map picture is kept on this PC: MapTiles\zoom\x\y.png in the app's data folder.</summary>
        public static string TilePath(string folder, int zoom, int x, int y) =>
            Path.Combine(folder, zoom.ToString(CultureInfo.InvariantCulture), x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture) + ".png");

        /// <summary>True when a map picture kept on this PC is recent enough to use without fetching it again.</summary>
        public static bool IsFresh(DateTime keptUtc, DateTime nowUtc) => nowUtc - keptUtc < KeepTiles && keptUtc <= nowUtc.AddMinutes(5);

        /// <summary>True for a zoom and column/row that exist.</summary>
        public static bool IsTile(int zoom, int x, int y) =>
            zoom >= 0 && zoom <= 19 && x >= 0 && y >= 0 && x < (1 << zoom) && y < (1 << zoom);

        /// <summary>
        /// The map pictures kept on this PC: removes those older than <see cref="KeepTiles"/>, then the oldest until no
        /// more than <paramref name="maxBytes"/> are kept. Returns how many bytes are kept.
        /// </summary>
        public static long Tidy(string folder, long maxBytes, DateTime nowUtc)
        {
            if (!Directory.Exists(folder)) return 0;
            var files = new List<FileInfo>();
            try
            {
                files = new DirectoryInfo(folder).EnumerateFiles("*.png", SearchOption.AllDirectories).ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return 0;
            }
            long total = 0;
            var kept = new List<FileInfo>();
            foreach (var f in files)
            {
                if (!IsFresh(f.LastWriteTimeUtc, nowUtc)) { TryDelete(f); continue; }
                kept.Add(f);
                total += f.Length;
            }
            foreach (var f in kept.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (total <= maxBytes) break;
                total -= f.Length;
                TryDelete(f);
            }
            return total;
        }

        /// <summary>Removes a file, quietly when it can't be.</summary>
        private static void TryDelete(FileInfo f)
        {
            try { f.Delete(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }
    }
}
