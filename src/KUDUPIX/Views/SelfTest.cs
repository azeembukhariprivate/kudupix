// KUDUPIX.exe --self-test: makes its own library of the sample photos and a video, and drives every page, the viewer,
// fixes, people, duplicates, export and the slideshow, keeping screenshots (run by the build on Windows).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Kudupix.Core;

namespace Kudupix.Views
{
    /// <summary>
    /// KUDUPIX.exe --self-test --samples folder: makes a small photo collection from the test photos and video (the
    /// ones the unit tests download) plus some made here, and uses the real app on it: the library and its folders,
    /// thumbnails, stars, tags, albums, search, the viewer and every fix, saving a copy, saving over the original and
    /// putting it back, a video, duplicates (and removing them), export, the slideshow, printing pages, the folders
    /// being watched, and every window in both themes. Its own data folder and settings are used, so the user's library
    /// isn't touched. Writes self-test.log next to the exe; exits with 0 when everything passed.
    /// </summary>
    public static class SelfTest
    {
        /// <summary>True while the self-test runs (errors are kept instead of shown).</summary>
        public static bool Running { get; private set; }
        /// <summary>Errors that weren't expected.</summary>
        public static List<string> Errors { get; } = new List<string>();

        /// <summary>The self-test's log.</summary>
        private static StringBuilder _log;
        /// <summary>The folder for the test's files.</summary>
        private static string _temp;
        /// <summary>The folder of sample photos.</summary>
        private static string _samples;

        /// <summary>A sample file's path.</summary>
        private static string Sample(string name)
        {
            var path = Path.Combine(_samples ?? string.Empty, name);
            if (!File.Exists(path)) throw new Exception($"the sample file {name} is missing (run the unit tests first, then --self-test --samples <their samples-cache folder>)");
            return path;
        }

        /// <summary>Runs every step and returns 0 when all passed.</summary>
        public static async Task<int> Run(string samples)
        {
            Running = true;
            _log = new StringBuilder();
            _samples = samples;
            _temp = Path.Combine(Path.GetTempPath(), "kudupix-selftest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(_temp);
            Settings.InMemory = new Dictionary<string, string>();
            AppPaths.Root = Path.Combine(_temp, "data");
            var pictures = Path.Combine(_temp, "Pictures");
            var videos = Path.Combine(_temp, "Videos");
            MainWindow main = null;
            Catalog catalog = null;
            MediaItem Find(string name) => catalog.Library.All().FirstOrDefault(i => i.Name == name);

            await Step("Load themes and styles", () => { ThemeManager.Init(ThemeMode.Light); return Task.CompletedTask; });
            await Step("Theme keys", () =>
            {
                foreach (var key in new[] { "WindowBg", "SurfaceBg", "SurfaceAltBg", "Text", "SubtleText", "Accent", "BorderBrush", "InputBorder", "SelectionBg", "ChipBg", "ChipText",
                                            "PrimaryButton", "SecondaryButton", "GhostButton", "LinkButton", "ChipRadio", "ChipToggle", "TableList",
                                            "IconPicture", "IconVideo", "IconStar", "IconAlbum", "IconTag", "IconCrop", "IconLevel", "IconWand", "IconEye", "IconTurnLeft",
                                            "IconTurnRight", "IconCopy", "IconFolder", "IconCalendar", "IconChevronLeft", "IconChevronRight", "IconSound", "IconPlay", "IconPause" })
                    Application.Current.FindResource(key);
                return Task.CompletedTask;
            });

            await Step("A photo collection to look at", () =>
            {
                Directory.CreateDirectory(pictures);
                Directory.CreateDirectory(Path.Combine(pictures, "Holiday"));
                Directory.CreateDirectory(videos);
                File.Copy(Sample("Canon_40D.jpg"), Path.Combine(pictures, "Canon_40D.jpg"));
                File.Copy(Sample("DSCN0010.jpg"), Path.Combine(pictures, "Holiday", "DSCN0010.jpg"));
                File.Copy(Sample("DSCN0010.jpg"), Path.Combine(pictures, "Holiday", "DSCN0010 (1).jpg")); // an exact copy
                File.Copy(Sample("portrait_6.jpg"), Path.Combine(pictures, "portrait_6.jpg"));
                File.Copy(Sample("landscape_3.jpg"), Path.Combine(pictures, "landscape_3.jpg"));
                File.Copy(Sample("Arbitro.tiff"), Path.Combine(pictures, "Arbitro.tiff"));
                File.Copy(Sample("QuickTime.mov"), Path.Combine(videos, "QuickTime.mov"));
                // The same photo, smaller and without its details, as messaging apps send it.
                var small = ImageOps.Shrink(Imaging.ToPixels(Imaging.Decode(Sample("DSCN0010.jpg"), 1, 0)), 320);
                Imaging.Save(small, null, Path.Combine(pictures, "WhatsApp Image 2026-11-02.jpg"), 80, false);
                // Photos made here, so the grid has more than one day and plenty to scroll.
                for (var i = 0; i < 24; i++)
                {
                    var path = Path.Combine(pictures, $"Made {i:00}.png");
                    Imaging.Save(Scene(160, 120, i + 1), null, path, 90, true);
                    File.SetLastWriteTime(path, new DateTime(2025, 1 + i % 12, 1 + i, 10, 0, 0));
                }
                Settings.Folders = new List<string> { pictures, videos };
                Settings.FoldersChosen = true;
                return Task.CompletedTask;
            });

            await Step("Main window and the library", async () =>
            {
                catalog = new Catalog();
                main = new MainWindow(catalog);
                OffScreen(main);
                main.Width = 1440;
                main.Height = 900;
                main.Show();
                catalog.Scan();
                await Wait(() => catalog.ScansDone >= 1, 60, "the folders to be looked through");
                Expect(catalog.Library.Count == 32, "32 photos and videos found, got " + catalog.Library.Count);
                await Wait(() => main.Grid.Items.Count == 32, 10, "the grid to show them");
                var gps = Find("DSCN0010.jpg");
                Expect(gps.HasPlace && gps.Camera == "NIKON COOLPIX P6000", "details read");
                Expect(Find("portrait_6.jpg").ShownHeight > Find("portrait_6.jpg").ShownWidth, "a photo taken upright is shown upright");
                Expect(Find("QuickTime.mov").IsVideo && Find("QuickTime.mov").Seconds > 4.9, "the video's length");
                Expect(main.Grid.Rows.Count(r => r.IsHeader) > 3, "grouped by day");
                Expect(catalog.StatusText().StartsWith("Watching 2 folders"), "status");
            });

            await Step("Thumbnails", async () =>
            {
                // The grid only asks for the tiles on screen: ask for all of them.
                var made = 0;
                var photos = catalog.Library.All().Where(i => !i.IsVideo).ToList();
                foreach (var p in photos)
                    if (Thumbs.Get(p, null, b => { if (b != null) made++; }) != null) made++;
                await Wait(() => Thumbs.Pending == 0, 90, "the small pictures");
                Pump();
                Note($"{made} of {photos.Count} photo thumbnails made");
                Expect(made >= 30, "photo thumbnails made, got " + made);
                var video = Thumbs.Get(Find("QuickTime.mov"), null, null);
                Note(video != null ? "video thumbnail made by Windows" : "Windows made no video thumbnail here (the tile shows a video sign)");
            });

            await Step("Details of a photo", () =>
            {
                main.Grid.Select(Find("DSCN0010.jpg"));
                main.Grid.ScrollTo(Find("DSCN0010.jpg"));
                Pump();
                return Task.CompletedTask;
            });

            await Step("Stars, tags, albums and search", async () =>
            {
                var data = catalog.Data;
                var gps = Find("DSCN0010.jpg");
                var canon = Find("Canon_40D.jpg");
                data.SetStars(new[] { gps.Path, canon.Path }, 4);
                data.AddTag(new[] { gps.Path }, "Italy");
                data.AddTag(new[] { gps.Path, canon.Path }, "favourites");
                var album = main.NewAlbum(new[] { gps, canon, Find("QuickTime.mov") }, "Best of 2008");
                Expect(album != null && album.Paths.Count == 3, "album made");
                main.Go(ViewKind.Album, album.Id);
                Expect(main.Grid.Items.Count == 3, "the album shows its 3 items");
                main.Go(ViewKind.Starred);
                Expect(main.Grid.Items.Count == 2, "starred");
                main.Go(ViewKind.Tag, "italy");
                Expect(main.Grid.Items.Count == 1, "tagged Italy");
                main.Go(ViewKind.Videos);
                Expect(main.Grid.Items.Count == 1, "videos");
                main.Go(ViewKind.Folder, Path.Combine(pictures, "Holiday"));
                Expect(main.Grid.Items.Count == 2, "a folder");
                main.Go(ViewKind.ByMonth);
                Expect(main.Grid.Rows.First().IsHeader && main.Grid.Rows.First().Title.Contains("2008") == false, "by month");
                main.Go(ViewKind.All);
                SetSearch(main, "nikon");
                await Wait(() => main.Grid.Items.Count == 2, 5, "search by camera");
                try
                {
                    SetSearch(main, "best 2008");
                    await Wait(() => main.Grid.Items.Count == 3, 5, () => "search by album (its name has the year too), got " + string.Join(", ", main.Grid.Items.Select(i => i.Name)));
                    SetSearch(main, "favourites 2008 nikon");
                    await Wait(() => main.Grid.Items.Count == 1, 5, () => "search by tag, year and camera, got " + string.Join(", ", main.Grid.Items.Select(i => i.Name)));
                    SetSearch(main, "videos 2005");
                    await Wait(() => main.Grid.Items.Count == 1 && main.Grid.Items[0].IsVideo, 5, () => "search for videos filmed in 2005, got " + string.Join(", ", main.Grid.Items.Select(i => i.Name)));
                }
                finally
                {
                    SetSearch(main, string.Empty);
                }
                await Wait(() => main.Grid.Items.Count == 32, 5, "search cleared");
                main.Grid.Select(canon);
                Pump();
                await Task.Delay(300);
            });

            await Step("Viewer and fixes", async () =>
            {
                var canon = Find("Canon_40D.jpg");
                main.Open(canon);
                var v = main.Viewer;
                await Wait(() => v.PictureShown, 30, "the photo");
                v.AutoFix();
                v.SetSlider("Brightness", 20);
                v.SetSlider("Warmth", 15);
                v.TurnShown(true);
                v.StartCrop();
                v.SetCrop(0.1, 0.05, 0.9, 0.95);
                Pump();
                Screenshots.All("Cropping");
                v.StartCrop();
                v.AddRedEye(0.5, 0.5);
                await Task.Delay(700);
                await Wait(() => v.PictureShown, 10, "the fixed photo");
                var kept = catalog.Data.Edit(canon.Path);
                Expect(kept != null && kept.AutoFix && kept.Turns == 1 && kept.Brightness == 20 && kept.HasCrop && kept.RedEye.Count == 1, "the fixes are kept in KUDUPIX");
                Expect(new FileInfo(canon.Path).Length == canon.Size, "the file itself isn't changed");
            });

            await Step("Save a copy", async () =>
            {
                var canon = Find("Canon_40D.jpg");
                var copy = await main.Viewer.SaveCopy();
                Expect(copy != null && Path.GetFileName(copy) == "Canon_40D (edited).jpg" && File.Exists(copy), "saved as Canon_40D (edited).jpg");
                var d = PhotoInfo.Read(copy);
                Expect(d.Taken == canon.Taken, "the copy keeps the date taken");
                Expect(d.Camera == "Canon EOS 40D", "and the camera");
                Expect(d.Orientation == 1, "and is marked upright");
                Expect(d.Height > d.Width, "turned (it was wider than high)");
                Expect(catalog.Library.Find(copy) != null, "the copy is in the library");
                Expect(catalog.Data.Stars(copy) == 4, "with the stars");
            });

            await Step("Save over the original, and put it back", async () =>
            {
                var item = Find("landscape_3.jpg");
                var before = File.ReadAllBytes(item.Path);
                var date = File.GetLastWriteTimeUtc(item.Path);
                main.Viewer.Show(main.Grid.Items.ToList(), item);
                Expect(main.Viewer.Item.Path == item.Path, "the photo asked for is shown");
                await Wait(() => main.Viewer.PictureShown, 30, "the photo");
                main.Viewer.SetSlider("Contrast", 30);
                Expect(await main.Viewer.SaveOver(false), "saved over");
                Expect(!File.ReadAllBytes(item.Path).SequenceEqual(before), "the file has the fix");
                Expect(File.GetLastWriteTimeUtc(item.Path) == date, "and keeps its date");
                Expect(catalog.Data.Edit(item.Path) == null, "the fix is in the file now, not kept separately");
                var kept = catalog.Originals.For(item.Path);
                Expect(kept.Count == 1 && File.ReadAllBytes(kept[0].Copy).SequenceEqual(before), "the untouched photo was kept first");
                Expect(PhotoInfo.Read(item.Path).Orientation == 1, "turned the right way and marked upright");
                await Wait(() => main.Viewer.PictureShown, 30, "the saved photo");
                Screenshots.All("Saved over the original");
                Expect(main.Viewer.PutBack(false), "put back");
                Expect(File.ReadAllBytes(item.Path).SequenceEqual(before), "the original is back");
                Expect(catalog.Originals.For(item.Path).Count == 0, "and no longer kept twice");
            });

            await Step("A video", async () =>
            {
                main.Viewer.Show(main.Grid.Items.ToList(), Find("QuickTime.mov"));
                await Wait(() => main.Viewer.VideoPlaying || main.Viewer.VideoProblem != null, 30, "the video to open");
                Note(main.Viewer.VideoPlaying ? $"the video plays ({main.Viewer.VideoSeconds:0.0} s)" : "Windows can't play it here: " + main.Viewer.VideoProblem + " (the plain-words note is shown)");
                await Task.Delay(800);
                Screenshots.All("A video");
                main.Viewer.Stop();
                main.CloseViewer();
            });

            await Step("Duplicates", async () =>
            {
                main.Go(ViewKind.Duplicates);
                var d = main.Duplicates;
                await Wait(() => !d.Working, 90, "the copies to be found");
                Expect(d.GroupCount == 1, "one group of copies, got " + string.Join(" / ", d.Rows.Select(r => string.Join(", ", r.Group.Items.Select(i => i.Name)))));
                var group = d.Rows[0];
                Expect(group.Group.Items.Count == 3, "the photo, its exact copy and the small one: got " + string.Join(", ", group.Group.Items.Select(i => i.Name)));
                Expect(group.Keep.Single().Name == "DSCN0010.jpg", "keep the original");
                Pump();
                Screenshots.All("Duplicates");
                d.RemoveOthers(false);
                await Task.Delay(300);
                Expect(!File.Exists(Path.Combine(pictures, "Holiday", "DSCN0010 (1).jpg")) && !File.Exists(Path.Combine(pictures, "WhatsApp Image 2026-11-02.jpg")), "the copies went to the Recycle Bin");
                Expect(File.Exists(Path.Combine(pictures, "Holiday", "DSCN0010.jpg")), "the original stayed");
                Expect(catalog.Library.Count == 31, "the library follows, got " + catalog.Library.Count);
                Expect(d.GroupCount == 0, "no copies left");
                main.Go(ViewKind.All);
            });

            await Step("Export", async () =>
            {
                var items = new[] { Find("DSCN0010.jpg"), Find("Canon_40D.jpg"), Find("QuickTime.mov") };
                var w = new ExportWindow(main, items, catalog.Data);
                OffScreen(w);
                w.Show();
                var folder = Path.Combine(_temp, "Export");
                var result = await w.Run(new ExportWindow.ExportOptions { Folder = folder, MaxSide = 64, Quality = 85, KeepPlace = false });
                w.Close();
                Expect(result.Saved == 3 && result.Problems.Count == 0, "3 saved: " + string.Join("; ", result.Problems));
                var gps = PhotoInfo.Read(Path.Combine(folder, "DSCN0010.jpg"));
                Expect(!gps.Latitude.HasValue, "the place was left out");
                Expect(gps.Taken.HasValue, "the date was kept");
                Expect(Math.Max(gps.Width, gps.Height) <= 64, "made smaller");
                var canon = PhotoInfo.Read(Path.Combine(folder, "Canon_40D.jpg"));
                Expect(canon.Height > canon.Width, "with the fixes (turned)");
                Expect(new FileInfo(Path.Combine(folder, "QuickTime.mov")).Length == Find("QuickTime.mov").Size, "the video copied as it is");
                var again = await new ExportWindow(main, items.Take(1).ToList(), catalog.Data).Run(new ExportWindow.ExportOptions { Folder = folder, MaxSide = 64 });
                Expect(Path.GetFileName(again.Files[0]) == "DSCN0010 (2).jpg", "never replaces a file");
            });

            await Step("Slideshow", async () =>
            {
                var photos = main.Grid.Items.Where(i => !i.IsVideo).Take(5).ToList();
                var s = new SlideshowWindow(photos, 0, catalog.Data);
                s.Show();
                await Wait(() => s.Showing, 20, "the first photo");
                s.Next(1);
                await Task.Delay(800);
                Expect(s.Index == 1, "the next photo");
                Screenshots.One(s, "Slideshow");
                s.Close();
            });

            await Step("Print pages", () =>
            {
                var photos = main.Grid.Items.Where(i => !i.IsVideo).Take(3).ToList();
                var problems = new List<string>();
                var doc = Printing.Document(photos, catalog.Data, new Size(816, 1056), problems);
                Expect(doc.Pages.Count == 3, "a page for each photo, got " + doc.Pages.Count + " (" + string.Join("; ", problems) + ")");
                return Task.CompletedTask;
            });

            await Step("Folders are watched", async () =>
            {
                var added = Path.Combine(pictures, "Holiday", "new arrival.jpg");
                File.Copy(Sample("Canon_40D.jpg"), added);
                await Wait(() => catalog.Library.Find(added) != null, 30, "a new photo to appear by itself");
                var starred = Find("DSCN0010.jpg");
                var moved = Path.Combine(pictures, "Holiday", "Italy 2008.jpg");
                File.Move(starred.Path, moved);
                await Wait(() => catalog.Library.Find(moved) != null && catalog.Library.Find(starred.Path) == null, 30, "a renamed photo to be followed");
                Expect(catalog.Data.Stars(moved) == 4 && catalog.Data.Tags(moved).Contains("Italy"), "its stars and tags follow it");
                File.Delete(added);
                await Wait(() => catalog.Library.Find(added) == null, 30, "a deleted photo to go");
            });

            await Step("Folders taken off the list", async () =>
            {
                var count = catalog.Library.Count;
                var inVideos = catalog.Library.All().Count(i => Library.Inside(i.Path, videos));
                Expect(inVideos > 0 && inVideos < count, "photos in both folders");
                try
                {
                    // Taken off: its photos go at once, before any look through the folders.
                    await Wait(() => !catalog.Scanning, 60, "the look through the folders to end");
                    Settings.Folders = new List<string> { videos };
                    catalog.FoldersChanged();
                    Expect(!catalog.Library.All().Any(i => Library.Inside(i.Path, pictures)), "the folder taken off the list is gone at once");
                    await Wait(() => !catalog.Scanning, 60, "the look through the folders to end");
                    Settings.Folders = new List<string> { pictures, videos };
                    catalog.FoldersChanged();
                    await Wait(() => catalog.Library.Count == count && !catalog.Scanning, 60, "the folder to be back");

                    // As right after installing: the usual folders are still being looked through when others are chosen.
                    var done = catalog.ScansDone;
                    catalog.Scan();
                    Settings.Folders = new List<string> { videos };
                    catalog.FoldersChanged();
                    await Wait(() => catalog.ScansDone >= done + 2 && !catalog.Scanning, 60, "the new folders to be looked through");
                    Expect(catalog.Library.Count == inVideos && catalog.Library.All().All(i => Library.Inside(i.Path, videos)),
                        "only the chosen folder's photos and videos, got " + catalog.Library.Count);
                }
                finally
                {
                    Settings.Folders = new List<string> { pictures, videos };
                    catalog.FoldersChanged();
                }
                await Wait(() => catalog.Library.Count == count && !catalog.Scanning, 60, "the first folders to be back");
                Expect(catalog.Data.Stars(Path.Combine(pictures, "Holiday", "Italy 2008.jpg")) == 4, "stars kept while a folder was off the list");
            });

            await Step("People: faces found on this PC", async () =>
            {
                Expect(main.People.Problem == null, "People works: " + main.People.Problem);
                var faces = Path.Combine(pictures, "Faces");
                Directory.CreateDirectory(faces);
                var lena = Imaging.ToPixels(Imaging.Decode(Sample("lena.jpg"), 1, 0));
                File.Copy(Sample("lena.jpg"), Path.Combine(faces, "Lena.jpg"));
                Imaging.Save(Mirror(lena), null, Path.Combine(faces, "Lena mirrored.jpg"), 90, true);
                Imaging.Save(ImageOps.Straighten(ImageOps.Shrink(lena, 360), 5), null, Path.Combine(faces, "Lena smaller.jpg"), 90, true);
                File.Copy(Sample("messi5.jpg"), Path.Combine(faces, "messi5.jpg"));
                File.Copy(Sample("audrybt1.png"), Path.Combine(faces, "audrybt1.png"));
                File.Copy(Sample("class57.png"), Path.Combine(faces, "class57.png"));
                await Wait(() => catalog.Library.All().Count(i => Library.Inside(i.Path, faces)) == 6, 60, "the face photos in the library");
                main.People.Wake();
                await Wait(() => catalog.Library.All().Where(i => !i.IsVideo).All(i => catalog.Faces.Done(i)) && !main.People.Busy, 240,
                    () => $"faces to be looked for ({main.People.Done} of {main.People.Total})");
                await Wait(() => main.People.Groups.Unnamed.Any(g => g.Count == 3), 30, () => "the three photos of Lena grouped, got groups of " + string.Join(", ", main.People.Groups.Unnamed.Select(g => g.Count)));
                Expect(catalog.Faces.Get(Path.Combine(faces, "class57.png")).Faces.Count >= 30, "the faces in the class photo");
                Note($"{catalog.Faces.All().Count} faces in {catalog.Faces.PhotoCount} photos");
                main.Go(ViewKind.People);
                Pump();
                Screenshots.All("People");
            });

            await Step("People: naming someone", async () =>
            {
                var faces = Path.Combine(pictures, "Faces");
                var group = main.People.Groups.Unnamed.First(g => g.Count == 3);
                main.PeoplePage.ShowGroup(group);
                Pump();
                // The name is typed into the box (it isn't only a list to choose from).
                var nameBox = FindChild<System.Windows.Controls.ComboBox>(main, c => System.Windows.Automation.AutomationProperties.GetName(c) == "Name");
                Expect(nameBox != null, "the name box");
                var typing = nameBox.Template.FindName("PART_EditableTextBox", nameBox) as System.Windows.Controls.TextBox;
                Expect(typing != null && typing.Visibility == Visibility.Visible && !typing.IsReadOnly, "a place to type the name");
                typing.Focus();
                typing.SelectedText = "Lena";
                Pump();
                Expect(nameBox.Text == "Lena", "the name typed, got " + nameBox.Text);
                Screenshots.All("Who is this");
                var lena = main.PeoplePage.NameGroup(nameBox.Text);
                Expect(lena != null && lena.Faces.Count == 3, "named");
                await Wait(() => main.People.Groups.PersonOf.Values.Count(p => p == lena) == 3, 20, "her faces");
                // A new photo of her joins her by itself.
                var darker = new EditRecipe { Brightness = -35 }.Apply(Imaging.ToPixels(Imaging.Decode(Sample("lena.jpg"), 1, 0)));
                Imaging.Save(darker, null, Path.Combine(faces, "Lena evening.jpg"), 90, true);
                await Wait(() => main.People.PhotoCount(lena) == 4, 90, () => "a new photo of her to join her, got " + main.People.PhotoCount(lena));
                main.Go(ViewKind.Person, lena.Id);
                Expect(main.Grid.Items.Count == 4, "her photos, got " + main.Grid.Items.Count);
                Pump();
                Screenshots.All("A person's photos");
                main.Go(ViewKind.All);
                SetSearch(main, "lena");
                await Wait(() => main.Grid.Items.Count == 4, 5, () => "search by name, got " + main.Grid.Items.Count);
                SetSearch(main, string.Empty);
                await Wait(() => main.Grid.Items.Count > 30, 5, "search cleared");
                main.Go(ViewKind.People);
                main.PeoplePage.ShowPerson(lena);
                Pump();
                Screenshots.All("A person");
            });

            await Step("People: faces in the viewer", async () =>
            {
                var faces = Path.Combine(pictures, "Faces");
                main.Go(ViewKind.All);
                main.Open(Find("Lena.jpg"));
                var v = main.Viewer;
                await Wait(() => v.PictureShown, 30, "the photo");
                v.ShowFaces(true);
                Pump();
                Expect(v.FaceFrames.Count == 1 && v.FaceFrames[0].Name == "Lena", "a frame with her name: " + string.Join(", ", v.FaceFrames.Select(f => f.Name)));
                Screenshots.All("Faces in the viewer");
                // "Not a face" on one of the class photo's faces: it's left out.
                var classPhoto = Path.Combine(faces, "class57.png");
                var before = catalog.Faces.Get(classPhoto).Faces.Count;
                catalog.People.NotAFace(FaceStore.Id(classPhoto, 0));
                main.Viewer.Show(main.Grid.Items.ToList(), Find("class57.png"));
                await Wait(() => v.PictureShown, 30, "the class photo");
                await Task.Delay(800);
                Pump();
                Expect(v.FaceFrames.Count == before - 1, $"a frame for each face but the one that isn't ({v.FaceFrames.Count} of {before})");
                Screenshots.All("Class photo faces");
                v.ShowFaces(false);
                main.CloseViewer();
            });

            await Step("Commands for scripts (kudupix --list, --export, --people)", () =>
            {
                catalog.SaveNow();
                (int Code, string Output) Script(params string[] args)
                {
                    var output = new StringWriter();
                    ScriptOutput.Capture = output;
                    Commands.SaveCopy = (item, edit, folder, size, quality, place) =>
                        ExportWindow.SaveCopy(item, edit, new ExportWindow.ExportOptions { Folder = folder, MaxSide = size, Quality = quality, KeepPlace = place });
                    try { return (Commands.Run(args), output.ToString()); }
                    finally { ScriptOutput.Capture = null; Commands.SaveCopy = null; }
                }
                var album = Script("--list", "--album", "Best of 2008");
                Note(album.Output.Trim());
                Expect(album.Code == 0 && album.Output.Contains("2 photos and 1 video"), "the album's photos and video");
                var her = main.People.PhotoCount(catalog.People.People().First(p => p.Name == "Lena"));
                var lena = Script("--list", "--person", "Lena");
                Expect(lena.Code == 0 && lena.Output.Contains($"{her} photos and 0 videos"), $"Lena's {her} photos, as on the People page, got " + lena.Output);
                Expect(Script("--people").Output.Contains($"{her}  Lena"), "--people counts her photos");
                var folder = Path.Combine(_temp, "Script export");
                var export = Script("--export", "--tag", "Italy", "--to", folder, "--size", "640");
                Note(export.Output.Trim());
                Expect(export.Code == 0, "--export: exit code 0, got " + export.Code);
                var saved = Directory.GetFiles(folder, "*.jpg");
                Expect(saved.Length == 1, "one copy saved, got " + saved.Length);
                var copy = PhotoInfo.Read(saved[0]);
                Expect(Math.Max(copy.Width, copy.Height) <= 640 && !copy.Latitude.HasValue, "a smaller copy without the place");
                return Task.CompletedTask;
            });

            await Step("Map: asked before going online", async () =>
            {
                // Map pictures made here, so the self-test never goes online.
                var tile = TestTile();
                MapView.TileSource = (z, x, y) => tile;
                Expect(!Settings.MapOnline, "the map isn't online until asked");
                main.Go(ViewKind.Map);
                await Wait(() => main.MapPage.ActualWidth > 0, 10, "the map page");
                Pump();
                Expect(main.MapPage.Asking, "it asks before fetching map pictures");
                Expect(main.MapPage.TilesDrawn == 0, "no map pictures before saying yes");
            });

            await Step("Map: where photos were taken", async () =>
            {
                var map = main.MapPage;
                map.Allow();
                Expect(!map.Asking && Settings.MapOnline, "yes is kept");
                await Wait(() => map.TilesDrawn > 0, 20, "the map pictures");
                await Task.Delay(500);
                Pump();
                // DSCN0010.jpg was renamed "Italy 2008.jpg" when the folders were watched.
                var pin = map.Pins.FirstOrDefault(p => p.Items.Any(i => i.Name == "Italy 2008.jpg"));
                Expect(pin != null, "a pin where the Italy photo was taken (pins: " + string.Join(" | ", map.Pins.Select(p => string.Join(", ", p.Items.Select(i => i.Name)))) + ")");
                var placed = catalog.Library.All().Where(i => i.HasPlace).ToList();
                Expect(map.Pins.Sum(p => p.Items.Count) == placed.Count, "every photo and video with a place has a pin: " + string.Join(", ", placed.Select(i => i.Name)));
                Note($"{map.Pins.Count} pins at zoom {map.Zoom}, {map.TilesDrawn} map pictures drawn");
                Expect(Directory.Exists(AppPaths.MapTiles) && Directory.EnumerateFiles(AppPaths.MapTiles, "*.png", SearchOption.AllDirectories).Any(), "map pictures kept on this PC");
                var zoom = map.Zoom;
                map.ZoomAt(zoom - 1, new Point(map.ActualWidth / 2, map.ActualHeight / 2));
                Expect(map.Zoom == zoom - 1, "zooms out");
                map.FitAll();
                Expect(map.Zoom == zoom, "back around the photos");
                Screenshots.All("Map");
                map.OpenPin(pin);
                Pump();
                Expect(main.Kind == ViewKind.Place && main.Grid.Items.Any(i => i.Name == "Italy 2008.jpg"), "the pin's photos in the grid");
                Expect(main.Grid.Items.All(i => i.HasPlace), "only photos taken there");
                Screenshots.All("Taken here");
                main.Go(ViewKind.All);
            });

            await Step("Folders window", () =>
            {
                var w = new SettingsWindow(main, true);
                w.AddFolder(AppPaths.Root);
                Expect(!w.Folders.Contains(AppPaths.Root), "KUDUPIX's own folder isn't added");
                w.AddFolder(Path.Combine(pictures, "Holiday"));
                Expect(w.Folders.Count == 2, "a folder inside one already there counts once");
                ShowAndClose(w);
                return Task.CompletedTask;
            });
            await Step("Settings window", () =>
            {
                var w = new SettingsWindow(main);
                OffScreen(w);
                w.Show();
                Pump();
                Expect(w.ActualHeight <= SystemParameters.WorkArea.Height, "it fits on the screen, " + w.ActualHeight + " of " + SystemParameters.WorkArea.Height);
                Note($"Settings: {w.Sections.ExtentHeight:0} high, {w.Sections.ViewportHeight:0} shown");
                // Every section can be reached: scrolled to the end, the last one is shown.
                w.Sections.ScrollToEnd();
                Pump();
                Expect(w.Sections.VerticalOffset + w.Sections.ViewportHeight >= w.Sections.ExtentHeight - 1, "scrolls to the last section");
                Screenshots.One(w, w.Title);
                w.Close();
                return Task.CompletedTask;
            });
            await Step("Portable mode: settings kept next to the app, and brought from this PC by a new portable copy", () =>
            {
                // (The self-test's own settings are kept in memory, so this uses a key of its own.)
                var key = @"Software\" + AppInfo.Name + @"\SelfTestPortable";
                SettingsStore.Set(key, "Theme", "Dark");
                try
                {
                    var copy = Path.Combine(_temp, "Portable copy");
                    Portable.BringIn(Path.Combine(_temp, "no files"), copy, key);
                    var brought = File.Exists(Path.Combine(copy, "settings.txt")) ? File.ReadAllText(Path.Combine(copy, "settings.txt")) : string.Empty;
                    Expect(brought.Contains(key + "\tTheme\tDark"), "the settings came along: " + brought.Replace("\n", " | "));
                    Portable.UseForTests(Path.Combine(_temp, "Portable data"));
                    try
                    {
                        SettingsStore.Set(key, "Theme", "Light");
                        Expect(SettingsStore.Get(key, "Theme") == "Light" && File.ReadAllText(Portable.SettingsFile).Contains("\tTheme\tLight"), "kept in the Data folder");
                    }
                    finally { Portable.UseForTests(null); }
                    Expect(SettingsStore.Get(key, "Theme") == "Dark", "the registry's own setting untouched");
                }
                finally { SettingsStore.DeleteKey(key); }
                return Task.CompletedTask;
            });
            await Step("About window", () => { ShowAndClose(About.Build(main)); return Task.CompletedTask; });
            foreach (var (code, heading) in new[] { ("ml", "ക്രമീകരണങ്ങൾ"), ("hi", "सेटिंग्स"), ("ar", "الإعدادات"), ("ta", "அமைப்புகள்") })
                await Step("In another language: " + code, () =>
                {
                    LangUi.Use(code);
                    try
                    {
                        Expect(Lang.Current == code, "the language to be loaded from the app");
                        var w = new SettingsWindow(main);
                        OffScreen(w);
                        w.Show();
                        Pump();
                        var texts = LangTexts(w);
                        Expect(texts.Any(t => t != null && t.Contains(heading)), "the settings window in the language: " + string.Join(" | ", texts.Take(8)));
                        Expect(!texts.Contains("Settings") && !texts.Contains("Appearance") && !texts.Contains("Updates"), "no English headings left: " + string.Join(" | ", texts.Take(12)));
                        Expect(w.FlowDirection == (code == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight), "Arabic windows mirrored, others not");
                        Screenshots.One(w, "Settings in " + code);
                        w.Close();
                        Pump();
                    }
                    finally
                    {
                        LangUi.Use("en");
                    }
                    return Task.CompletedTask;
                });
            await Step("Export window", () => { ShowAndClose(new ExportWindow(main, main.Grid.Items.Take(4).ToList(), catalog.Data)); return Task.CompletedTask; });

            await Step("Dark theme", async () =>
            {
                ThemeManager.Apply(ThemeMode.Dark);
                main.Grid.Select(Find("Canon_40D.jpg"));
                Pump();
                Screenshots.All("Dark theme");
                main.Open(Find("Canon_40D.jpg"));
                await Wait(() => main.Viewer.PictureShown, 30, "the photo");
                Screenshots.All("Dark theme viewer");
                main.CloseViewer();
                ShowAndClose(new SettingsWindow(main));
                ThemeManager.Apply(ThemeMode.Light);
            });

            await Step("Everything is kept for next time", () =>
            {
                var count = catalog.Library.Count;
                main.Close(); // saves
                var again = new Catalog();
                Expect(again.Library.Count == count, "the library");
                Expect(again.Data.Albums().Any(a => a.Name == "Best of 2008"), "the album");
                Expect(again.Data.Stars(Path.Combine(pictures, "Holiday", "Italy 2008.jpg")) == 4, "the stars");
                Expect(again.Data.Edit(Path.Combine(pictures, "Canon_40D.jpg"))?.AutoFix == true, "the fixes");
                Expect(again.People.FindByName("lena")?.Faces.Count >= 3, "the people named");
                Expect(again.Faces.PhotoCount >= 30, "the faces found");
                again.Dispose();
                return Task.CompletedTask;
            });

            _log.AppendLine(Errors.Count == 0 ? "SELF-TEST PASSED" : $"SELF-TEST FAILED ({Errors.Count})");
            try { File.WriteAllText(Path.Combine(Path.GetDirectoryName(AppInfo.ExePath) ?? ".", "self-test.log"), _log.ToString()); }
            catch { /* read-only folder */ }
            try { Directory.Delete(_temp, true); }
            catch { /* ignore */ }
            return Errors.Count == 0 ? 0 : 1;
        }

        /// <summary>A picture flipped left to right.</summary>
        private static Pixels Mirror(Pixels p)
        {
            var o = new Pixels(p.Width, p.Height);
            for (var y = 0; y < p.Height; y++)
                for (var x = 0; x < p.Width; x++)
                    Buffer.BlockCopy(p.Bgra, (y * p.Width + p.Width - 1 - x) * 4, o.Bgra, (y * p.Width + x) * 4, 4);
            return o;
        }

        /// <summary>Types in the search box.</summary>
        private static void SetSearch(MainWindow main, string text)
        {
            var box = FindChild<System.Windows.Controls.TextBox>(main, t => System.Windows.Automation.AutomationProperties.GetName(t) == "Search");
            box.Text = text;
            box.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(box), 0, System.Windows.Input.Key.Enter) { RoutedEvent = UIElement.KeyDownEvent });
        }

        /// <summary>The first control of this kind that matches, inside another.</summary>
        private static T FindChild<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
        {
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (c is T t && match(t)) return t;
                var found = FindChild(c, match);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>A made-up photo: a gradient with blocks, different for each number.</summary>
        private static Pixels Scene(int w, int h, int seed)
        {
            var random = new Random(seed * 7919);
            var blocks = new int[8, 6];
            for (var bx = 0; bx < 8; bx++)
                for (var by = 0; by < 6; by++)
                    blocks[bx, by] = random.Next(0, 200);
            var tint = random.Next(0, 3);
            var p = new Pixels(w, h);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var v = blocks[x * 8 / w, y * 6 / h] + 20 * x / w;
                    p.Set(x, y, (byte)Math.Min(255, v + (tint == 0 ? 40 : 0)), (byte)Math.Min(255, v + (tint == 1 ? 40 : 0)), (byte)Math.Min(255, v + (tint == 2 ? 40 : 0)));
                }
            return p;
        }

        // ================================================================== helpers

        /// <summary>Runs one step, writing to the log whether it passed.</summary>
        private static async Task Step(string name, Func<Task> action)
        {
            var before = Errors.Count;
            var started = DateTime.UtcNow;
            try
            {
                await action();
                Pump();
                Screenshots.All(name);
                if (Errors.Count > before) throw new Exception(string.Join(" | ", Errors.Skip(before)));
                _log.AppendLine($"ok    {name} ({(DateTime.UtcNow - started).TotalSeconds:0.0}s)");
            }
            catch (Exception ex)
            {
                if (Errors.Count == before) Errors.Add(name + ": " + ex.Message);
                _log.AppendLine("FAIL  " + name + ": " + ex);
            }
        }

        /// <summary>A plain map picture (pale land, a road grid) for the map steps.</summary>
        private static byte[] TestTile()
        {
            var visual = new System.Windows.Media.DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE8, 0xEE, 0xE0)), null, new Rect(0, 0, 256, 256));
                var road = new System.Windows.Media.Pen(System.Windows.Media.Brushes.White, 3);
                for (var i = 32; i < 256; i += 64)
                {
                    dc.DrawLine(road, new Point(i, 0), new Point(i, 256));
                    dc.DrawLine(road, new Point(0, i), new Point(256, i));
                }
            }
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(256, 256, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using (var ms = new MemoryStream())
            {
                encoder.Save(ms);
                return ms.ToArray();
            }
        }

        /// <summary>Adds a note to the log under the step.</summary>
        private static void Note(string text) => _log.AppendLine("      " + text);

        /// <summary>Fails the step when the condition isn't true.</summary>
        private static void Expect(bool condition, string what)
        {
            if (!condition) throw new Exception("expected " + what);
        }

        /// <summary>Waits until the condition is true (failing after some seconds, saying why).</summary>
        private static async Task Wait(Func<bool> condition, int seconds, Func<string> what)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (!condition())
            {
                if (DateTime.UtcNow > until) throw new Exception("timed out waiting for " + what());
                await Task.Delay(50);
            }
        }

        /// <summary>Waits until the condition is true (failing after some seconds).</summary>
        private static async Task Wait(Func<bool> condition, int seconds, string what)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (!condition())
            {
                if (DateTime.UtcNow > until) throw new Exception("timed out waiting for " + what);
                await Task.Delay(50);
            }
        }

        /// <summary>Lets the windows handle what's waiting.</summary>
        private static void Pump()
        {
            foreach (Window w in Application.Current.Windows) w.UpdateLayout();
            Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        }

        /// <summary>Puts a window where it can't be seen.</summary>
        private static void OffScreen(Window w)
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.WindowState = WindowState.Normal;
            w.Left = -20000;
            w.Top = -20000;
            w.ShowActivated = false;
            w.ShowInTaskbar = false;
        }

        /// <summary>Shows a window, takes its screenshot and closes it.</summary>
        private static void ShowAndClose(Window w)
        {
            OffScreen(w);
            w.Show();
            Pump();
            Screenshots.One(w, w.Title);
            w.Close();
        }

        /// <summary>Every text a window shows (its title too), for checking it's in the chosen language.</summary>
        private static List<string> LangTexts(Window w)
        {
            var list = new List<string> { w.Title };
            void Walk(DependencyObject o)
            {
                if (o is System.Windows.Controls.TextBlock t) list.Add(t.Text);
                else if (o is System.Windows.Controls.ContentControl c && c.Content is string text) list.Add(text);
                foreach (var child in LogicalTreeHelper.GetChildren(o))
                    if (child is DependencyObject d) Walk(d);
            }
            Walk(w);
            return list;
        }
    }
}
