// The Map page: pins where photos and videos were taken, on OpenStreetMap's map. The map pictures are the only part
// of KUDUPIX that goes online here, only while the map is open and only once the person has said yes; they are kept in
// MapTiles\ for 30 days so the same ones aren't fetched again. Photos and their details are never sent anywhere.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Kudupix.Controls;
using Kudupix.Core;

namespace Kudupix.Views
{
    /// <summary>The map of where photos were taken.</summary>
    public sealed class MapView : Grid
    {
        /// <summary>The main window.</summary>
        private readonly MainWindow _main;
        /// <summary>The map: map pictures under the pins.</summary>
        private readonly Canvas _map = new Canvas { ClipToBounds = true, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        /// <summary>The map pictures.</summary>
        private readonly Canvas _tiles = new Canvas { IsHitTestVisible = false };
        /// <summary>The pins.</summary>
        private readonly Canvas _pinLayer = new Canvas();
        /// <summary>How many have a place.</summary>
        private readonly TextBlock _summary = Ui.Subtle(string.Empty, 12.5, false);
        /// <summary>Asks before going online.</summary>
        private readonly Border _ask;
        /// <summary>Shown when nothing has a place.</summary>
        private readonly Border _none;
        /// <summary>The credit OpenStreetMap asks for.</summary>
        private readonly Border _credit;

        /// <summary>The zoom shown.</summary>
        private int _zoom = PhotoMap.MinZoom;
        /// <summary>The middle of the view, in map pixels at <see cref="_zoom"/>.</summary>
        private double _x, _y;
        /// <summary>True once the view has been put around the photos.</summary>
        private bool _placed;
        /// <summary>The photos and videos with a place.</summary>
        private List<MediaItem> _items = new List<MediaItem>();
        /// <summary>The pins at <see cref="_pinsZoom"/>.</summary>
        private List<MapPin> _pins = new List<MapPin>();
        private int _pinsZoom = -1;
        /// <summary>The map pictures and pins on screen, by key.</summary>
        private readonly Dictionary<string, Image> _tilesShown = new Dictionary<string, Image>();
        private readonly Dictionary<string, FrameworkElement> _pinsShown = new Dictionary<string, FrameworkElement>();
        /// <summary>Where a drag started, and whether it moved.</summary>
        private Point? _from;
        private bool _dragged;
        /// <summary>The pin the mouse went down on.</summary>
        private MapPin _downPin;

        /// <summary>For the self-test: map pictures made on this PC, so nothing goes online. Null: OpenStreetMap.</summary>
        public static Func<int, int, int, byte[]> TileSource { get; set; }

        /// <summary>Map pictures read this session (the latest few hundred).</summary>
        private static readonly Dictionary<string, BitmapSource> Memory = new Dictionary<string, BitmapSource>();
        private static readonly LinkedList<string> MemoryOrder = new LinkedList<string>();
        /// <summary>Map pictures being fetched, and those that failed (tried again a minute later).</summary>
        private static readonly HashSet<string> Fetching = new HashSet<string>();
        private static readonly Dictionary<string, DateTime> Failed = new Dictionary<string, DateTime>();
        /// <summary>At most two map pictures are fetched at once, as OpenStreetMap asks.</summary>
        private static readonly SemaphoreSlim Downloads = new SemaphoreSlim(2);
        /// <summary>One connection for all map pictures (made the first time).</summary>
        private static HttpClient _http;
        /// <summary>True once old map pictures have been tidied this session.</summary>
        private static bool _tidied;

        /// <summary>Makes the page.</summary>
        public MapView(MainWindow main)
        {
            _main = main;
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition());

            var bar = Ui.Columns(Ui.Auto, Ui.Star(), Ui.Auto, Ui.Auto, Ui.Auto);
            bar.Margin = new Thickness(18, 12, 18, 10);
            bar.Children.Add(Ui.Text("Map", 18, bold: true).At(0, 0));
            _summary.VerticalAlignment = VerticalAlignment.Center;
            bar.Children.Add(_summary.Margin(14, 3, 0, 0).At(0, 1));
            bar.Children.Add(Ui.Small(Ui.Button("Show all", "IconPin", "SecondaryButton", (s, e) => FitAll())).Tip("Show every photo with a place").At(0, 2));
            bar.Children.Add(Ui.Small(Ui.Button("Closer", "IconPlus", "SecondaryButton", (s, e) => ZoomAt(_zoom + 1, Middle))).Margin(8, 0, 0, 0).At(0, 3));
            bar.Children.Add(Ui.Small(Ui.Button("Further", null, "SecondaryButton", (s, e) => ZoomAt(_zoom - 1, Middle))).Margin(8, 0, 0, 0).At(0, 4));
            Children.Add(bar.At(0));

            var area = new Grid();
            area.Res(Panel.BackgroundProperty, "SurfaceAltBg");
            _map.Children.Add(_tiles);
            _map.Children.Add(_pinLayer);
            area.Children.Add(_map);

            var credit = Ui.Link(PhotoMap.Credit, (s, e) => AppInfo.OpenUrl("https://www.openstreetmap.org/copyright"));
            credit.ToolTip = "Map pictures from OpenStreetMap";
            _credit = new Border { Child = credit, Padding = new Thickness(8, 3, 8, 3), CornerRadius = new CornerRadius(5, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom }
                .Res(Border.BackgroundProperty, "SurfaceBg");
            area.Children.Add(_credit);

            var allow = Ui.Button("Show the map", "IconPin", "PrimaryButton", (s, e) => Allow());
            var notNow = Ui.Button("Not now", null, "SecondaryButton", (s, e) => _main.Go(ViewKind.All));
            _ask = Ui.Card(Ui.Column(
                Ui.Heading("Show the map?", 16),
                Ui.Subtle("The map is made of map pictures that KUDUPIX fetches from OpenStreetMap, only while the map is open. Like any online map, OpenStreetMap can tell which part of the world is shown. Your photos and their details are never sent.", 12.5).Margin(0, 8, 0, 0),
                Ui.Subtle("The map pictures are kept on this PC for 30 days, so they aren't fetched again. You can turn the map off in Settings.", 12.5).Margin(0, 6, 0, 0),
                Ui.Row(allow, notNow.Margin(8, 0, 0, 0)).Margin(0, 14, 0, 0)), 22);
            _ask.MaxWidth = 460;
            _ask.HorizontalAlignment = HorizontalAlignment.Center;
            _ask.VerticalAlignment = VerticalAlignment.Center;
            area.Children.Add(_ask);

            _none = Ui.Card(Ui.Column(
                Ui.Heading("No places yet", 16),
                Ui.Subtle("None of the photos and videos here says where it was taken. Phones keep the place when the camera is allowed to use the location.", 12.5).Margin(0, 8, 0, 0)), 22);
            _none.MaxWidth = 460;
            _none.HorizontalAlignment = HorizontalAlignment.Center;
            _none.VerticalAlignment = VerticalAlignment.Center;
            area.Children.Add(_none);
            Children.Add(area.At(1));

            _map.SizeChanged += (s, e) =>
            {
                if (!_placed && _map.ActualWidth > 0) FitAll();
                else Draw();
            };
            _map.MouseLeftButtonDown += OnDown;
            _map.MouseMove += OnMove;
            _map.MouseLeftButtonUp += OnUp;
            _map.LostMouseCapture += (s, e) => _from = null;
            _map.MouseWheel += (s, e) =>
            {
                ZoomAt(_zoom + (e.Delta > 0 ? 1 : -1), e.GetPosition(_map));
                e.Handled = true;
            };
        }

        /// <summary>True while it asks before going online (for the self-test).</summary>
        public bool Asking => _ask.Visibility == Visibility.Visible;
        /// <summary>The pins at the zoom shown (for the self-test).</summary>
        public IReadOnlyList<MapPin> Pins => _pins;
        /// <summary>How many map pictures are drawn (for the self-test).</summary>
        public int TilesDrawn => _tilesShown.Values.Count(i => i.Source != null);
        /// <summary>The zoom shown.</summary>
        public int Zoom => _zoom;

        /// <summary>The middle of the view on screen.</summary>
        private Point Middle => new Point(_map.ActualWidth / 2, _map.ActualHeight / 2);

        /// <summary>Shows the photos with a place (those the search finds, when something is typed).</summary>
        public void Fill()
        {
            var was = _items.Count;
            _items = _main.ViewItems().Where(i => i.HasPlace).ToList();
            _summary.Text = Format.Count(_items.Count, "photo or video with a place", "photos and videos with a place");
            _none.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _ask.Visibility = _items.Count > 0 && !Settings.MapOnline ? Visibility.Visible : Visibility.Collapsed;
            _credit.Visibility = Settings.MapOnline ? Visibility.Visible : Visibility.Collapsed;
            _pinsZoom = -1;
            if (!_tidied && Settings.MapOnline)
            {
                _tidied = true;
                Task.Run(() => PhotoMap.Tidy(AppPaths.MapTiles, 300L * 1024 * 1024, DateTime.UtcNow));
            }
            if (was == 0 && _items.Count > 0) _placed = false;
            if (!_placed && _map.ActualWidth > 0) FitAll();
            else Draw();
        }

        /// <summary>The person said yes: the map may fetch its pictures from now on.</summary>
        public void Allow()
        {
            Settings.MapOnline = true;
            Fill();
        }

        /// <summary>Puts every photo with a place in view.</summary>
        public void FitAll()
        {
            if (_map.ActualWidth <= 0) return;
            var fit = PhotoMap.Fit(_items, _map.ActualWidth, _map.ActualHeight);
            _zoom = fit.Zoom;
            (_x, _y) = PhotoMap.Clamp(_zoom, fit.X, fit.Y, _map.ActualWidth, _map.ActualHeight);
            _placed = _items.Count > 0;
            Draw();
        }

        /// <summary>Zooms in or out, keeping the place under <paramref name="at"/> where it is.</summary>
        public void ZoomAt(int zoom, Point at)
        {
            zoom = Math.Max(PhotoMap.MinZoom, Math.Min(PhotoMap.MaxZoom, zoom));
            if (zoom == _zoom || _map.ActualWidth <= 0) return;
            double w = _map.ActualWidth, h = _map.ActualHeight;
            var scale = Math.Pow(2, zoom - _zoom);
            var px = _x - w / 2 + at.X;
            var py = _y - h / 2 + at.Y;
            _zoom = zoom;
            (_x, _y) = PhotoMap.Clamp(zoom, px * scale - (at.X - w / 2), py * scale - (at.Y - h / 2), w, h);
            Draw();
        }

        /// <summary>Shows a pin's photos in the grid.</summary>
        public void OpenPin(MapPin pin)
        {
            if (pin?.Box != null) _main.Go(ViewKind.Place, pin.Box.ToString());
        }

        // ================================================================== the mouse

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            var at = e.GetPosition(_map);
            if (e.ClickCount == 2)
            {
                ZoomAt(_zoom + 1, at);
                e.Handled = true;
                return;
            }
            _downPin = PinAt(e.OriginalSource as DependencyObject);
            _from = at;
            _dragged = false;
            _map.CaptureMouse();
            e.Handled = true;
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (_from == null || e.LeftButton != MouseButtonState.Pressed) return;
            var at = e.GetPosition(_map);
            var dx = at.X - _from.Value.X;
            var dy = at.Y - _from.Value.Y;
            if (!_dragged && Math.Abs(dx) + Math.Abs(dy) < 4) return;
            _dragged = true;
            _map.Cursor = Cursors.SizeAll;
            (_x, _y) = PhotoMap.Clamp(_zoom, _x - dx, _y - dy, _map.ActualWidth, _map.ActualHeight);
            _from = at;
            Draw();
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            var pin = _downPin;
            var dragged = _dragged;
            _from = null;
            _downPin = null;
            _map.Cursor = Cursors.Hand;
            if (_map.IsMouseCaptured) _map.ReleaseMouseCapture();
            if (!dragged && pin != null) OpenPin(pin);
        }

        /// <summary>The pin a part of the screen belongs to, if any.</summary>
        private static MapPin PinAt(DependencyObject o)
        {
            while (o != null)
            {
                if (o is FrameworkElement f && f.Tag is MapPin pin) return pin;
                o = o is Visual || o is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(o) : LogicalTreeHelper.GetParent(o);
            }
            return null;
        }

        // ================================================================== drawing

        /// <summary>Puts the map pictures and pins where the view is now.</summary>
        private void Draw()
        {
            double w = _map.ActualWidth, h = _map.ActualHeight;
            if (w <= 0 || h <= 0) return;
            var left = _x - w / 2;
            var top = _y - h / 2;

            // Map pictures, only once the person said yes.
            var wanted = new HashSet<string>();
            if (Settings.MapOnline && _items.Count > 0)
            {
                foreach (var (tx, ty) in PhotoMap.TilesFor(_zoom, _x, _y, w, h))
                {
                    var key = Key(_zoom, tx, ty);
                    wanted.Add(key);
                    if (!_tilesShown.TryGetValue(key, out var img))
                    {
                        img = new Image { Width = PhotoMap.TileSize, Height = PhotoMap.TileSize, Stretch = Stretch.Fill };
                        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                        _tilesShown[key] = img;
                        _tiles.Children.Add(img);
                        img.Source = Cached(key);
                        if (img.Source == null) Request(_zoom, tx, ty);
                    }
                    Canvas.SetLeft(img, Math.Round(tx * (double)PhotoMap.TileSize - left));
                    Canvas.SetTop(img, Math.Round(ty * (double)PhotoMap.TileSize - top));
                }
            }
            foreach (var gone in _tilesShown.Keys.Where(k => !wanted.Contains(k)).ToList())
            {
                _tiles.Children.Remove(_tilesShown[gone]);
                _tilesShown.Remove(gone);
            }

            // Pins.
            if (_pinsZoom != _zoom)
            {
                _pins = PhotoMap.Pins(_items, _zoom);
                _pinsZoom = _zoom;
                _pinLayer.Children.Clear();
                _pinsShown.Clear();
            }
            var shown = new HashSet<string>();
            foreach (var pin in _pins)
            {
                var sx = pin.X - left;
                var sy = pin.Y - top;
                if (sx < -60 || sy < -60 || sx > w + 60 || sy > h + 60) continue;
                shown.Add(pin.Key);
                if (!_pinsShown.TryGetValue(pin.Key, out var el))
                {
                    el = MakePin(pin);
                    _pinsShown[pin.Key] = el;
                    _pinLayer.Children.Add(el);
                }
                Canvas.SetLeft(el, Math.Round(sx - 27));
                Canvas.SetTop(el, Math.Round(sy - 27));
            }
            foreach (var gone in _pinsShown.Keys.Where(k => !shown.Contains(k)).ToList())
            {
                _pinLayer.Children.Remove(_pinsShown[gone]);
                _pinsShown.Remove(gone);
            }
        }

        /// <summary>A pin: the newest photo there, small, with how many there are.</summary>
        private FrameworkElement MakePin(MapPin pin)
        {
            var first = pin.Items[0];
            var picture = new Image { Stretch = Stretch.UniformToFill, Width = 50, Height = 50 };
            var holder = new Grid { Width = 50, Height = 50, ClipToBounds = true };
            var sign = Ui.Icon(first.IsVideo ? "IconVideo" : "IconPicture", 18);
            sign.HorizontalAlignment = HorizontalAlignment.Center;
            sign.VerticalAlignment = VerticalAlignment.Center;
            sign.Res(TextElement.ForegroundProperty, "SubtleText");
            holder.Children.Add(sign);
            holder.Children.Add(picture);
            var thumb = Thumbs.Get(first, _main.Catalog.Data.Edit(first.Path), b => { if (b != null) picture.Source = b; });
            if (thumb != null) picture.Source = thumb;
            var frame = new Border { Child = holder, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8), Width = 54, Height = 54 }
                .Res(Border.BorderBrushProperty, "SurfaceBg").Res(Border.BackgroundProperty, "SurfaceAltBg");
            frame.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Opacity = 0.35 };
            holder.Clip = new RectangleGeometry(new Rect(0, 0, 50, 50), 6, 6);

            var g = new Grid { Width = 54, Height = 54, Tag = pin };
            g.Children.Add(frame);
            if (pin.Items.Count > 1)
            {
                var count = new Border
                {
                    Child = Ui.Text(pin.Items.Count.ToString("N0", CultureInfo.CurrentCulture), 11, "AccentText", bold: true),
                    Padding = new Thickness(6, 1, 6, 1),
                    CornerRadius = new CornerRadius(9),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, -8, -10, 0),
                }.Res(Border.BackgroundProperty, "Accent");
                g.Children.Add(count);
            }
            var newest = pin.Items[0].When;
            var oldest = pin.Items[pin.Items.Count - 1].When;
            var when = newest.Date == oldest.Date
                ? newest.ToString("d MMM yyyy", CultureInfo.CurrentCulture)
                : oldest.ToString("MMM yyyy", CultureInfo.CurrentCulture) + " – " + newest.ToString("MMM yyyy", CultureInfo.CurrentCulture);
            g.ToolTip = Format.Count(pin.Items.Count, "photo or video", "photos and videos") + " · " + when + "\n" + Lang.T("Click to see them, or zoom in to spread them out.");
            System.Windows.Automation.AutomationProperties.SetName(g, Format.Count(pin.Items.Count, "photo or video", "photos and videos"));
            return g;
        }

        // ================================================================== map pictures

        /// <summary>A map picture's key.</summary>
        private static string Key(int z, int x, int y) => z + "/" + x + "/" + y;

        /// <summary>A map picture already read this session, or null.</summary>
        private static BitmapSource Cached(string key)
        {
            if (!Memory.TryGetValue(key, out var b)) return null;
            MemoryOrder.Remove(key);
            MemoryOrder.AddFirst(key);
            return b;
        }

        /// <summary>Keeps a map picture in memory (the latest 400).</summary>
        private static void Remember(string key, BitmapSource b)
        {
            if (Memory.ContainsKey(key)) MemoryOrder.Remove(key);
            Memory[key] = b;
            MemoryOrder.AddFirst(key);
            while (MemoryOrder.Count > 400)
            {
                Memory.Remove(MemoryOrder.Last.Value);
                MemoryOrder.RemoveLast();
            }
        }

        /// <summary>Gets a map picture: from this PC when kept recently, else from OpenStreetMap; then draws it.</summary>
        private void Request(int z, int x, int y)
        {
            var key = Key(z, x, y);
            if (!PhotoMap.IsTile(z, x, y) || Fetching.Contains(key)) return;
            if (Failed.TryGetValue(key, out var when) && DateTime.UtcNow - when < TimeSpan.FromMinutes(1)) return;
            Fetching.Add(key);
            var source = TileSource;
            Task.Run(async () =>
            {
                BitmapSource bitmap = null;
                try
                {
                    var bytes = await Fetch(z, x, y, source).ConfigureAwait(false);
                    if (bytes != null) bitmap = Decode(bytes);
                }
                catch
                {
                    bitmap = null;
                }
                await Dispatcher.InvokeAsync(() =>
                {
                    Fetching.Remove(key);
                    if (bitmap == null)
                    {
                        Failed[key] = DateTime.UtcNow;
                        return;
                    }
                    Failed.Remove(key);
                    Remember(key, bitmap);
                    if (_tilesShown.TryGetValue(key, out var img)) img.Source = bitmap;
                });
            });
        }

        /// <summary>The bytes of a map picture, kept on this PC after fetching (null when it can't be had).</summary>
        private static async Task<byte[]> Fetch(int z, int x, int y, Func<int, int, int, byte[]> source)
        {
            var path = PhotoMap.TilePath(AppPaths.MapTiles, z, x, y);
            byte[] kept = null;
            try
            {
                if (File.Exists(path))
                {
                    kept = File.ReadAllBytes(path);
                    if (IsPng(kept) && PhotoMap.IsFresh(File.GetLastWriteTimeUtc(path), DateTime.UtcNow)) return kept;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                kept = null;
            }

            byte[] bytes = null;
            if (source != null) bytes = source(z, x, y);
            else
            {
                await Downloads.WaitAsync().ConfigureAwait(false);
                try
                {
                    var response = await Http.GetAsync(PhotoMap.TileUrl(z, x, y)).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode) bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException || ex is IOException)
                {
                    bytes = null;
                }
                finally
                {
                    Downloads.Release();
                }
            }
            if (!IsPng(bytes)) return IsPng(kept) ? kept : null; // offline: an older one will do
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var temp = path + ".part";
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(path)) File.Delete(path);
                File.Move(temp, path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Not kept: it is fetched again next time.
            }
            return bytes;
        }

        /// <summary>The connection for map pictures, saying which app asks (as OpenStreetMap requires), nothing about the person.</summary>
        private static HttpClient Http
        {
            get
            {
                if (_http == null)
                {
                    var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                    http.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.Name + "/" + AppInfo.VersionText + " (+" + AppInfo.RepoUrl + ")");
                    _http = http;
                }
                return _http;
            }
        }

        /// <summary>True for PNG bytes.</summary>
        private static bool IsPng(byte[] b) => b != null && b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47;

        /// <summary>A map picture from its bytes, ready for any thread.</summary>
        private static BitmapSource Decode(byte[] bytes)
        {
            using (var ms = new MemoryStream(bytes))
            {
                var b = new BitmapImage();
                b.BeginInit();
                b.CacheOption = BitmapCacheOption.OnLoad;
                b.StreamSource = ms;
                b.EndInit();
                b.Freeze();
                return b;
            }
        }

        /// <summary>Removes the map pictures kept on this PC (when the map is turned off).</summary>
        public static void Forget()
        {
            Memory.Clear();
            MemoryOrder.Clear();
            try
            {
                if (Directory.Exists(AppPaths.MapTiles)) Directory.Delete(AppPaths.MapTiles, true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Removed next time.
            }
        }
    }
}
