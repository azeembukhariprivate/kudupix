// The commands for scripts: listing photos by stars, tags, albums, people and days, saving copies, and mistakes.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kudupix.Core;

namespace Kudupix.Tests
{
    public static partial class Program
    {
        /// <summary>Runs a command as a script would: its exit code and what it wrote.</summary>
        private static (int Code, string Output) Script(params string[] args)
        {
            var output = new StringWriter();
            ScriptOutput.Capture = output;
            try
            {
                return (Commands.Run(args), output.ToString().Replace("\r\n", "\n"));
            }
            finally
            {
                ScriptOutput.Capture = null;
            }
        }

        private static void TestScriptCommands()
        {
            var photos = Folder("script/Pictures");
            var canon = Put(photos, "canon.jpg", Samples.Canon);
            var gps = Put(Path.Combine(photos, "Holiday"), "DSCN0010.JPG", Samples.Gps);
            var lena = Put(photos, "lena.jpg", Samples.Lena);
            File.SetLastWriteTimeUtc(lena, new DateTime(2020, 1, 2, 12, 0, 0, DateTimeKind.Utc));
            var phone = Path.Combine(photos, "phone.mp4");
            File.WriteAllBytes(phone, PhoneVideo());

            var savedRoot = AppPaths.Root;
            AppPaths.Root = Folder("script/data");
            Commands.FoldersOverride = new List<string> { photos };
            var copies = new List<(string Path, bool Edited, int Size, bool Place)>();
            Commands.SaveCopy = (item, edit, folder, size, quality, place) =>
            {
                var target = Names.Unique(Path.Combine(folder, item.Name));
                File.Copy(item.Path, target);
                copies.Add((item.Path, edit != null && !edit.IsEmpty, size, place));
                if (item.Name == "lena.jpg" && size == 640) throw new IOException("the disk is full");
                return target;
            };
            try
            {
                // What KUDUPIX keeps: stars, tags, an album and a person.
                var data = new UserData(AppPaths.UserDataFile);
                data.SetStars(new[] { canon, gps }, 4);
                data.SetStars(new[] { lena }, 2);
                data.AddTag(new[] { gps, phone }, "Italy");
                data.AddToAlbum(data.AddAlbum("Best of 2008"), new[] { canon, gps });
                data.SetEdit(gps, new EditRecipe { Turns = 1 });
                data.Save();
                var people = new PeopleData(AppPaths.PeopleFile);
                people.Name(new[] { FaceStore.Id(lena, 0) }, "Lena");
                people.Save();

                var all = Script("--list");
                Equal(ScriptExit.Done, all.Code, "listed: 0 (" + all.Output + ")");
                Check(all.Output.Contains("3 photos and 1 video ("), "the count: " + all.Output);
                var lines = all.Output.Split('\n').Where(l => l.Length > 10 && l[4] == '-' && l[7] == '-').ToList();
                Equal(4, lines.Count, "a line each");
                Check(lines.Any(l => l.StartsWith("2008-10-22 16:28  ****   " + gps + "  #Italy  [Best of 2008]")), "a photo with its stars, tag and album: " + all.Output);
                Check(lines.IndexOf(lines.First(l => l.Contains("lena.jpg"))) < lines.IndexOf(lines.First(l => l.Contains("canon.jpg"))), "newest first");
                Check(!Directory.Exists(Path.Combine(AppPaths.Root, "Thumbs")) && !File.Exists(AppPaths.LibraryFile), "nothing KUDUPIX keeps is written");

                Check(Script("--list", "--stars", "4").Output.Contains("2 photos and 0 videos"), "at least 4 stars");
                Check(Script("--list", "--album", "best OF 2008", "--tag", "italy").Output.Contains("1 photo and 0 videos"), "an album and a tag together");
                var italy = Script("--list", "--tag", "Italy");
                Check(italy.Output.Contains("1 photo and 1 video") && italy.Output.Contains("phone.mp4"), "a tag on a video: " + italy.Output);
                Check(Script("--list", "--videos").Output.Contains("0 photos and 1 video"), "only videos");
                Check(Script("--list", "--photos", "--after", "2008-06-01", "--before", "2008-12-31").Output.Contains("1 photo and 0 videos"), "between two days");
                Check(Script("--list", "--search", "canon").Output.Contains("canon.jpg"), "words, like the search box");
                Check(Script("--list", "--search", "lena 2020").Output.Contains("1 photo and 0 videos"), "a person's name and a year in the search");
                Check(Script("--list", "--folder", Path.Combine(photos, "Holiday")).Output.Contains("1 photo and 0 videos"), "in one folder");
                var lenaOnly = Script("--list", "--person", "lena");
                Check(lenaOnly.Code == 0 && lenaOnly.Output.Contains("lena.jpg") && lenaOnly.Output.Contains("1 photo and 0 videos"), "a person: " + lenaOnly.Output);
                var none = Script("--list", "--stars", "5");
                Check(none.Code == ScriptExit.Found && none.Output.Contains("None fit."), "none fit: 1");

                var csv = Path.Combine(_root, "script", "list.csv");
                Equal(ScriptExit.Done, Script("--list", "--tag", "Italy", "--csv", csv).Code, "a CSV list");
                var rows = File.ReadAllLines(csv);
                Check(rows.Length == 3 && rows[0].StartsWith("Path,Kind,Taken,Stars,Tags,Albums") && rows.Any(r => r.StartsWith(gps + ",photo,2008-10-22 16:28:39,4,Italy,Best of 2008,640,480,")), "the CSV: " + string.Join(" | ", rows));

                // --export
                var dest = Path.Combine(_root, "script", "out");
                var export = Script("--export", "--album", "Best of 2008", "--to", dest, "--size", "1024");
                Equal(ScriptExit.Done, export.Code, "exported: 0 (" + export.Output + ")");
                Check(File.Exists(Path.Combine(dest, "canon.jpg")) && File.Exists(Path.Combine(dest, "DSCN0010.JPG")) && export.Output.Contains("Saved 2 copies in " + dest + "."), "the copies: " + export.Output);
                Check(copies.Count == 2 && copies.All(c => c.Size == 1024 && !c.Place) && copies.Single(c => c.Edited).Path == gps, "with their fixes, the size, no place");
                Equal(ScriptExit.Done, Script("--export", "--person", "Lena", "--to", dest, "--keep-place").Code, "a person's photos");
                Check(copies.Last().Place && copies.Last().Size == 0, "kept the place, the size it is");
                var failing = Script("--export", "--stars", "2", "--to", dest, "--size", "640");
                Check(failing.Code == ScriptExit.Found && failing.Output.Contains("Couldn't be saved: " + lena + ": the disk is full") && failing.Output.Contains("Saved 2 copies"), "one couldn't be saved: " + failing.Output);
                Equal(ScriptExit.Found, Script("--export", "--stars", "5", "--to", dest).Code, "none to save: 1");

                // --albums, --tags, --people
                Check(Script("--albums").Output.Contains("     2  Best of 2008"), "albums");
                Check(Script("--tags").Output.Contains("     2  Italy"), "tags");
                Check(Script("--people").Output.Contains("     1  Lena"), "people");

                // Mistakes.
                Equal(ScriptExit.WrongUse, Script("--list", "--album", "Nowhere").Code, "an album that isn't there");
                Equal(ScriptExit.WrongUse, Script("--list", "--tag", "Mars").Code, "a tag no photo has");
                Equal(ScriptExit.WrongUse, Script("--list", "--person", "Nobody").Code, "someone not in People");
                Equal(ScriptExit.WrongUse, Script("--list", "--stars", "6").Code, "too many stars");
                Equal(ScriptExit.WrongUse, Script("--list", "--after", "30/06/2025").Code, "a day written another way");
                Equal(ScriptExit.WrongUse, Script("--list", "--after", "2025-02-01", "--before", "2025-01-01").Code, "after later than before");
                Equal(ScriptExit.WrongUse, Script("--list", "--photos", "--videos").Code, "both kinds");
                Equal(ScriptExit.WrongUse, Script("--list", "holiday").Code, "words without --search");
                Equal(ScriptExit.WrongUse, Script("--export", "--tag", "Italy").Code, "no --to");
                Equal(ScriptExit.WrongUse, Script("--export", "--to", dest, "--size", "huge").Code, "a size it doesn't know");
                Equal(ScriptExit.WrongUse, Script("--export", "--to", csv).Code, "--to a file");
                Equal(ScriptExit.WrongUse, Script("--albums", "--stars", "3").Code, "--albums takes nothing");

                var help = Script("--help");
                Check(help.Code == 0 && help.Output.Contains("kudupix --export [<which>] --to <folder>") && help.Output.Contains("Exit codes:"), "help");
                Check(Commands.IsScript(new[] { "--list" }) && Commands.IsScript(new[] { "--people" }) && !Commands.IsScript(new string[0]) &&
                      !Commands.IsScript(new[] { "--self-test", "--samples", "x" }), "script command lines");
            }
            finally
            {
                AppPaths.Root = savedRoot;
                Commands.FoldersOverride = null;
                Commands.SaveCopy = null;
            }
        }
    }
}
