// KUDUPIX's commands for scripts (no window): list photos and videos by stars, tags, albums, people, dates and words,
// and save copies of them (with their fixes, smaller if asked). Photos and videos are only ever read.
// What this writes stays in English. lang.py: only Lang.T texts
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Kudupix.Core
{
    public static class Commands
    {
        /// <summary>What --help shows.</summary>
        public const string HelpText =
@"Commands for scripts (they open no window). They look through the folders KUDUPIX shows, as it would, and only
ever read your photos and videos.

  kudupix --list [<which>] [--csv <file>]
      The photos and videos, newest first: when they were taken, their stars, the file, and their tags and albums.
      Exit code 0 when some fit, 1 when none do.

  kudupix --export [<which>] --to <folder> [--size full|2048|1600|1024|640] [--quality <60-100>] [--keep-place]
      Saves copies into the folder, with the fixes made in KUDUPIX. A file already there is never replaced.
      --size        the longest side in pixels (full: as it is, the usual)
      --quality     how good the JPEG copies are (88 unless given)
      --keep-place  keep where photos were taken (left out unless given)
      Exit code 0 when every copy was saved, 1 when none fit or some couldn't be saved.

  Which photos and videos (all of them unless given; each one given narrows it down):
      --album <name>       in this album               --stars <1-5>      with at least this many stars
      --tag <tag>          with this tag               --person <name>    with this person in them
      --search <words>     like the search box         --after <day>, --before <day>   taken then (yyyy-MM-dd)
      --photos, --videos   only photos, only videos    --folder <folder>  only in this folder (and its folders)

  kudupix --albums | --tags | --people
      The albums, tags or people named in KUDUPIX, with how many photos and videos each has.

  kudupix --help | --version";

        /// <summary>The folders to look through (the tests' own; null: the ones chosen in Settings).</summary>
        public static List<string> FoldersOverride { get; set; }

        /// <summary>
        /// Saves one copy into a folder with its fixes, at most so many pixels on its longest side (0: as it is), and
        /// returns the file made (set by Program.Main: Windows' own readers and writers; the tests use a stand-in).
        /// </summary>
        public static Func<MediaItem, EditRecipe, string, int, int, bool, string> SaveCopy { get; set; }

        /// <summary>True when the command line asks for a script command rather than a window.</summary>
        public static bool IsScript(string[] args)
        {
            var first = args.FirstOrDefault(a => a.StartsWith("--", StringComparison.Ordinal))?.ToLowerInvariant();
            return first == "--list" || first == "--export" || first == "--albums" || first == "--tags" || first == "--people" ||
                   first == "--help" || first == "--version" || args.Any(a => a == "-h" || a == "/?");
        }

        /// <summary>Runs a script command and returns its exit code.</summary>
        public static int Run(string[] args) => ScriptOutput.Run(() =>
        {
            if (args.Any(a => a == "-h" || a == "/?")) return ScriptOutput.Help(HelpText);
            var cmd = ScriptArgs.Parse(args, "photos", "videos", "keep-place");
            switch (cmd.Command)
            {
                case "help": return ScriptOutput.Help(HelpText);
                case "version":
                    ScriptOutput.Line($"{AppInfo.Name} {AppInfo.VersionText}");
                    return ScriptExit.Done;
                case "list": return List(cmd);
                case "export": return Export(cmd);
                case "albums":
                case "tags":
                case "people": return Names(cmd);
                default: throw new ScriptUsageException($"Unknown command --{cmd.Command}.");
            }
        });

        // ================================================================== what KUDUPIX knows

        /// <summary>The library brought up to date with the folders (in memory only: nothing KUDUPIX keeps is changed), and the stars, tags and albums.</summary>
        private sealed class Known
        {
            public Library Library;
            public UserData Data;
            public PeopleData People;
            public FaceStore Faces;
        }

        /// <summary>Reads what KUDUPIX keeps, and looks through the folders for anything new or changed since.</summary>
        private static Known Load(bool people)
        {
            var known = new Known { Library = new Library(AppPaths.LibraryFile), Data = new UserData(AppPaths.UserDataFile) };
            known.Library.Load();
            known.Data.Load();
            if (people)
            {
                known.People = new PeopleData(AppPaths.PeopleFile);
                known.People.Load();
                known.Faces = new FaceStore(AppPaths.FacesFile);
                known.Faces.Load();
            }
            var folders = Roots.Clean(FoldersOverride ?? (Settings.FoldersChosen ? Settings.Folders : Settings.UsualFolders()));
            if (folders.Count == 0) throw new InvalidOperationException("No folders are chosen in KUDUPIX's Settings.");
            known.Library.KeepInside(folders);
            var result = known.Library.Scan(folders, AppPaths.Root, default, n => ScriptOutput.Progress($"\r  Looking through the folders: {n:N0}   "));
            ScriptOutput.Progress("\r" + new string(' ', 50) + "\r");
            foreach (var (from, to) in result.Moved)
            {
                known.Data.Move(from, to);
                known.People?.Move(from, to);
                known.Faces?.Move(from, to);
            }
            return known;
        }

        // ================================================================== which ones

        /// <summary>Reads the options that say which photos and videos.</summary>
        private static Func<Known, List<MediaItem>> ReadWhich(ScriptArgs cmd, out bool needsPeople)
        {
            var album = cmd.Value("album");
            var tag = cmd.Value("tag");
            var person = cmd.Value("person");
            var stars = cmd.Number("stars", 0, 1, 5);
            var words = Search.Words(cmd.Value("search"));
            var after = Day(cmd, "after");
            var before = Day(cmd, "before");
            var photos = cmd.Has("photos");
            var videos = cmd.Has("videos");
            if (photos && videos) throw new ScriptUsageException("--photos and --videos together leave nothing out: give one of them, or neither.");
            var folder = cmd.Value("folder");
            if (folder != null)
            {
                try { folder = Path.GetFullPath(folder); }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException) { throw new ScriptUsageException($"\"{folder}\" isn't a valid folder name."); }
            }
            if (after.HasValue && before.HasValue && after > before) throw new ScriptUsageException("--after is later than --before.");
            needsPeople = person != null || words.Count > 0; // names work in search, as in the window

            return known =>
            {
                var data = known.Data;
                HashSet<string> inAlbum = null, withTag = null, withPerson = null;
                if (album != null)
                {
                    var a = data.Albums().FirstOrDefault(x => string.Equals(x.Name, album, StringComparison.CurrentCultureIgnoreCase)) ??
                            throw new ScriptUsageException($"There's no album called \"{album}\". --albums lists them.");
                    inAlbum = new HashSet<string>(a.Paths, StringComparer.OrdinalIgnoreCase);
                }
                if (tag != null)
                {
                    var t = UserData.CleanTag(tag);
                    if (!data.AllTags().Any(x => string.Equals(x.Tag, t, StringComparison.CurrentCultureIgnoreCase)))
                        throw new ScriptUsageException($"No photo has the tag \"{t}\". --tags lists them.");
                    withTag = data.PathsWithTag(t);
                }
                if (person != null) withPerson = PhotosOf(known, person);
                var names = words.Count > 0 ? NamesIn(known) : null;
                return known.Library.All().Where(i =>
                        (!photos || !i.IsVideo) && (!videos || i.IsVideo) &&
                        (folder == null || Library.Inside(i.Path, folder)) &&
                        (inAlbum == null || inAlbum.Contains(i.Path)) &&
                        (withTag == null || withTag.Contains(i.Path)) &&
                        (withPerson == null || withPerson.Contains(i.Path)) &&
                        (stars == 0 || data.Stars(i.Path) >= stars) &&
                        (!after.HasValue || i.When.Date >= after.Value) &&
                        (!before.HasValue || i.When.Date <= before.Value) &&
                        (words.Count == 0 || Search.Matches(i, words, data.Tags(i.Path),
                            data.AlbumsOf(i.Path).Select(a => a.Name).Concat(names.TryGetValue(i.Path, out var n) ? n : Enumerable.Empty<string>()).ToList())))
                    .OrderByDescending(i => i.When).ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList();
            };
        }

        /// <summary>A day given as yyyy-MM-dd.</summary>
        private static DateTime? Day(ScriptArgs cmd, string name)
        {
            var text = cmd.Value(name);
            if (text == null) return null;
            if (!DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                throw new ScriptUsageException($"--{name} needs a day written like 2025-06-30.");
            return day;
        }

        /// <summary>The photos a named person is in: faces they were named on, and those KUDUPIX is sure are theirs.</summary>
        private static HashSet<string> PhotosOf(Known known, string name)
        {
            var person = known.People.People().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase)) ??
                         throw new ScriptUsageException($"There's no one called \"{name}\" in People. --people lists them.");
            var groups = FaceGroups.Work(known.Faces.All(), known.People.People(), known.People.NotFaces());
            return new HashSet<string>(groups.FacesOf(person).Concat(person.Faces).Select(id => FaceStore.Split(id).Path), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>The names of the people in each photo.</summary>
        private static Dictionary<string, List<string>> NamesIn(Known known)
        {
            var names = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var people = known.People.People().Where(p => p.Name.Length > 0).ToList();
            if (people.Count == 0) return names;
            var groups = FaceGroups.Work(known.Faces.All(), people, known.People.NotFaces());
            foreach (var p in people)
                foreach (var path in groups.FacesOf(p).Concat(p.Faces).Select(id => FaceStore.Split(id).Path).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!names.TryGetValue(path, out var list)) names[path] = list = new List<string>();
                    list.Add(p.Name);
                }
            return names;
        }

        // ================================================================== --list

        private static int List(ScriptArgs cmd)
        {
            if (cmd.Plain.Count > 0) throw new ScriptUsageException($"--list doesn't take \"{cmd.Plain[0]}\" (--search looks for words).");
            var which = ReadWhich(cmd, out var people);
            var csv = cmd.Value("csv");
            cmd.NothingElse();
            if (csv != null) csv = Path.GetFullPath(csv);

            var known = Load(people);
            var items = which(known);
            foreach (var i in items)
            {
                var tags = known.Data.Tags(i.Path);
                var albums = known.Data.AlbumsOf(i.Path).Select(a => a.Name).ToList();
                var stars = known.Data.Stars(i.Path);
                ScriptOutput.Line($"{i.When.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}  {new string('*', stars),-5}  {i.Path}" +
                                  (tags.Count > 0 ? "  #" + string.Join(" #", tags) : string.Empty) +
                                  (albums.Count > 0 ? "  [" + string.Join("] [", albums) + "]" : string.Empty));
            }
            var photos = items.Count(i => !i.IsVideo);
            ScriptOutput.Line(items.Count == 0 ? "None fit." : $"{Plural(photos, "photo")} and {Plural(items.Count - photos, "video")} ({Format.Size(items.Sum(i => i.Size))}).");
            if (csv != null)
            {
                WriteCsv(csv, items, known.Data);
                ScriptOutput.Line("The list is in " + csv);
            }
            return items.Count > 0 ? ScriptExit.Done : ScriptExit.Found;
        }

        /// <summary>The list as a CSV file (opens in Excel, UTF-8 with its mark).</summary>
        private static void WriteCsv(string path, IEnumerable<MediaItem> items, UserData data)
        {
            var sb = new StringBuilder("Path,Kind,Taken,Stars,Tags,Albums,Width,Height,Seconds,Camera,Latitude,Longitude,Size\r\n");
            foreach (var i in items)
                sb.Append(string.Join(",", Csv(i.Path), i.IsVideo ? "video" : "photo", i.When.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    data.Stars(i.Path).ToString(CultureInfo.InvariantCulture), Csv(string.Join("; ", data.Tags(i.Path))),
                    Csv(string.Join("; ", data.AlbumsOf(i.Path).Select(a => a.Name))), i.ShownWidth.ToString(CultureInfo.InvariantCulture),
                    i.ShownHeight.ToString(CultureInfo.InvariantCulture), i.IsVideo ? Math.Round(i.Seconds).ToString(CultureInfo.InvariantCulture) : string.Empty,
                    Csv(i.Camera), i.Latitude?.ToString("0.######", CultureInfo.InvariantCulture) ?? string.Empty,
                    i.Longitude?.ToString("0.######", CultureInfo.InvariantCulture) ?? string.Empty, i.Size.ToString(CultureInfo.InvariantCulture))).Append("\r\n");
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        /// <summary>A CSV value, quoted when it needs to be.</summary>
        private static string Csv(string s)
        {
            s = s ?? string.Empty;
            return s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }

        // ================================================================== --export

        private static int Export(ScriptArgs cmd)
        {
            if (cmd.Plain.Count > 0) throw new ScriptUsageException($"--export doesn't take \"{cmd.Plain[0]}\" (--to says where).");
            var which = ReadWhich(cmd, out var people);
            var to = cmd.Value("to") ?? throw new ScriptUsageException("--export needs --to <folder>.");
            var size = cmd.Choice("size", "full", "full", "2048", "1600", "1024", "640");
            var maxSide = size == "full" ? 0 : int.Parse(size, CultureInfo.InvariantCulture);
            var quality = cmd.Number("quality", 88, 60, 100);
            var keepPlace = cmd.Has("keep-place");
            cmd.NothingElse();
            try { to = Path.GetFullPath(to); }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException) { throw new ScriptUsageException($"\"{to}\" isn't a valid folder name."); }
            if (File.Exists(to)) throw new ScriptUsageException("--to needs a folder; that's a file.");

            var known = Load(people);
            var items = which(known);
            if (items.Count == 0)
            {
                ScriptOutput.Line("None fit, so nothing was saved.");
                return ScriptExit.Found;
            }
            var save = SaveCopy ?? throw new InvalidOperationException("Copies can't be made here.");
            Directory.CreateDirectory(to);
            ScriptOutput.Line($"Saving {Plural(items.Count, "copy", "copies")} in {to}...");
            var saved = 0;
            var problems = new List<string>();
            for (var n = 0; n < items.Count; n++)
            {
                var item = items[n];
                ScriptOutput.Progress($"\r  {n + 1:N0} of {items.Count:N0}   ");
                try
                {
                    save(item, known.Data.Edit(item.Path), to, maxSide, quality, keepPlace);
                    saved++;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is InvalidOperationException || ex is ArgumentException)
                {
                    problems.Add(item.Path + ": " + ex.Message);
                }
            }
            ScriptOutput.Progress("\r" + new string(' ', 30) + "\r");
            foreach (var p in problems) ScriptOutput.Line("  Couldn't be saved: " + p);
            ScriptOutput.Line($"Saved {Plural(saved, "copy", "copies")} in {to}.");
            return problems.Count == 0 ? ScriptExit.Done : ScriptExit.Found;
        }

        // ================================================================== --albums, --tags, --people

        private static int Names(ScriptArgs cmd)
        {
            if (cmd.Plain.Count > 0) throw new ScriptUsageException($"--{cmd.Command} takes nothing after it.");
            cmd.NothingElse();
            var known = Load(cmd.Command == "people");
            var here = new HashSet<string>(known.Library.All().Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
            List<(string Name, int Count)> rows;
            if (cmd.Command == "albums") rows = known.Data.Albums().Select(a => (a.Name, a.Paths.Count(here.Contains))).ToList();
            else if (cmd.Command == "tags") rows = known.Data.AllTags().Select(t => (t.Tag, known.Data.PathsWithTag(t.Tag).Count(here.Contains))).ToList();
            else
            {
                var groups = FaceGroups.Work(known.Faces.All(), known.People.People(), known.People.NotFaces());
                rows = known.People.People().Where(p => !p.Hidden && p.Name.Length > 0)
                    .Select(p => (p.Name, groups.FacesOf(p).Concat(p.Faces).Select(id => FaceStore.Split(id).Path).Distinct(StringComparer.OrdinalIgnoreCase).Count(here.Contains))).ToList();
            }
            foreach (var (name, count) in rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase))
                ScriptOutput.Line($"{count,6:N0}  {name}");
            if (rows.Count == 0)
                ScriptOutput.Line(cmd.Command == "albums" ? "No albums yet." : cmd.Command == "tags" ? "No tags yet." : "No one is named in People yet.");
            return ScriptExit.Done;
        }

        /// <summary>"1 photo", "3 photos".</summary>
        public static string Plural(int n, string one, string many = null) =>
            n.ToString("N0", CultureInfo.InvariantCulture) + " " + (n == 1 ? one : many ?? one + "s");
    }
}
