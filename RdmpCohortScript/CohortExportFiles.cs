// The three files of one cohort's export, made in memory first so that a cohort the format cannot carry leaves no
// files, and then written to a folder. The single export and the export of many cohorts both use it, so their files
// are the same.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Rdmp.Core.Curation.Data.Cohort;
using Rdmp.Core.Repositories;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace RdmpCohortScript;

/// <summary>One cohort's build script and catalogue manifest, ready to write with its requirement placeholder.</summary>
internal sealed class CohortExportFiles
{
    public const string ScriptFile = "build.script.yaml";
    public const string ManifestFile = "catalogue-manifest.yaml";
    public const string RequirementFile = "requirement.md";

    public CohortIdentificationConfiguration Cohort { get; }
    public string Script { get; }
    public string Manifest { get; }

    /// <summary>One sentence for each set the script gives another name, because two sets of the cohort share a name.</summary>
    public IReadOnlyList<string> Notes { get; }

    /// <summary>Makes both files. Throws <see cref="CohortScriptExportException"/> when the cohort cannot be exported.</summary>
    public CohortExportFiles(CohortIdentificationConfiguration cic, IRDMPPlatformRepositoryServiceLocator locator)
    {
        Cohort = cic;
        var writer = new BuildScriptWriter(cic, locator);
        Script = writer.Document();
        Notes = writer.Notes();
        Manifest = new CatalogueManifestWriter(locator).ForCohort(cic);

        // text that cannot be written as UTF-8 stops the export here, before any file is touched
        _scriptBytes = Bytes(Script, "build script");
        _manifestBytes = Bytes(Manifest, "catalogue manifest");
    }

    private byte[] Bytes(string text, string what)
    {
        try
        {
            return StrictUtf8.GetBytes(text);
        }
        catch (EncoderFallbackException e)
        {
            // the text just before the broken character, so a person can find it in RDMP
            var before = text[Math.Max(0, e.Index - 40)..Math.Max(0, e.Index)];
            throw new CohortScriptExportException(CohortScriptRefusal.TextCannotBeWritten,
                $"Cohort {Cohort.ID} \"{Cohort.Name}\" holds half a character pair, for example what is left of an emoji that was cut in two. A file cannot hold it, so the {what} cannot be written. In the {what} it comes right after this text: {before}. Remove the broken character in RDMP, then export again.");
        }
    }

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private readonly byte[] _scriptBytes;
    private readonly byte[] _manifestBytes;

    /// <summary>True when the folder already holds a build script or a manifest that writing would replace.</summary>
    public static bool WouldReplace(DirectoryInfo dir) =>
        File.Exists(Path.Join(dir.FullName, ScriptFile)) || File.Exists(Path.Join(dir.FullName, ManifestFile));

    /// <summary>
    /// Says why writing into the folder would replace another cohort's export, or gives null when the folder holds no
    /// build script or this cohort's. A folder is known by the cohort id in its script's header, not by its name,
    /// because two cohorts can have one name, or names that differ only by a character the file system cannot hold.
    /// </summary>
    public string OtherExportIn(DirectoryInfo dir)
    {
        var path = Path.Join(dir.FullName, ScriptFile);
        if (!File.Exists(path))
            return null;

        var (id, name) = ExportedFrom(File.ReadAllText(path));
        if (id == Cohort.ID)
            return null;

        return id == null
            ? $"The folder {dir.FullName} holds a build script that does not say which cohort it was exported from, so it may be another cohort's or written by hand. Export cohort {Cohort.ID} \"{Cohort.Name}\" into another folder, or move that script first."
            : $"The folder {dir.FullName} holds the export of cohort {id} \"{name}\", not of cohort {Cohort.ID} \"{Cohort.Name}\". Export this cohort into another folder, or move that export first.";
    }

    // the cohort id and name in a build script's exported-from block, or nulls when the script has none
    private static (int? Id, string Name) ExportedFrom(string text)
    {
        try
        {
            var document = new Deserializer().Deserialize<Dictionary<object, object>>(text);
            if (document?.GetValueOrDefault("exported-from") is Dictionary<object, object> from &&
                from.GetValueOrDefault("cohort-id") is string idText && int.TryParse(idText, out var id))
                return (id, from.GetValueOrDefault("cohort-name") as string);
        }
        catch (YamlException)
        {
        }

        return (null, null);
    }

    /// <summary>
    /// Writes the build script and the manifest into the folder, replacing earlier ones, and a requirement placeholder
    /// when the folder has no requirement yet. A requirement is written by hand from the request, because the
    /// cohort's description is often unrelated to it, so it is never replaced.
    /// </summary>
    public void WriteTo(DirectoryInfo dir) => StagedCohortExport.ReplaceAll(new[] { Stage(dir) });

    /// <summary>
    /// Writes the files under temporary names in the folder and replaces nothing yet. A write that fails removes
    /// the temporary files and leaves an earlier export as it was. <see cref="StagedCohortExport.ReplaceAll"/>
    /// then puts the files of one or more exports in place. <paramref name="replaceFile"/> stands in for
    /// <see cref="File.Replace(string,string,string)"/> in a test of a replace that fails.
    /// </summary>
    public StagedCohortExport Stage(DirectoryInfo dir, Action<string, string, string> replaceFile = null)
    {
        // looked at again here, because another export may have come into the folder since the command checked it
        if (OtherExportIn(dir) is { } other)
            throw new CohortScriptExportException(CohortScriptRefusal.FolderHoldsAnotherExport, other);

        foreach (var name in new[] { ScriptFile, ManifestFile })
        {
            var path = Path.Join(dir.FullName, name);
            var problem = Directory.Exists(path) ? "is a folder"
                : File.Exists(path) && new FileInfo(path).IsReadOnly ? "is read-only"
                : null;
            if (problem != null)
                throw new CohortScriptExportException(CohortScriptRefusal.ExportFileCannotBeReplaced,
                    $"{path} {problem}, so the export of cohort {Cohort.ID} \"{Cohort.Name}\" cannot put its file there. Nothing was written. {(problem == "is read-only" ? "Take the read-only mark off the file" : "Move the folder away")}, or export into another folder.");
        }

        var staged = new StagedCohortExport(dir, replaceFile);
        try
        {
            staged.Add(ScriptFile, _scriptBytes, true);
            staged.Add(ManifestFile, _manifestBytes, true);

            // a placeholder, so a character that UTF-8 cannot hold in the cohort's name becomes a question mark
            if (!File.Exists(Path.Join(dir.FullName, RequirementFile)))
                staged.Add(RequirementFile, Encoding.UTF8.GetBytes($"<!-- Write the requirement for '{Cohort.Name}' here. -->\n"), false);
        }
        catch
        {
            staged.Discard();
            throw;
        }

        return staged;
    }
}

/// <summary>
/// The files of one export, written under temporary names beside the places they go to. Putting them in place keeps
/// each earlier file aside until every file of every export is in place, so a failure puts the earlier files back.
/// </summary>
internal sealed class StagedCohortExport
{
    private readonly DirectoryInfo _dir;

    // the highest folder this export made, so a discarded export removes every folder it made and no other
    private readonly DirectoryInfo _firstFolderMade;
    private readonly List<(string Temporary, string Target, bool ReplaceExisting)> _files = new();

    // the files put in place so far, each with the place its earlier file is kept aside, or null when there was
    // none. Replaced says whether the replace finished: one that fails can leave the earlier file under either name.
    private readonly List<(string Target, string KeptAside, bool Replaced)> _inPlace = new();
    private readonly Action<string, string, string> _replaceFile;

    public StagedCohortExport(DirectoryInfo dir, Action<string, string, string> replaceFile = null)
    {
        _replaceFile = replaceFile ?? File.Replace;
        _dir = dir;
        for (var folder = dir; folder != null && !folder.Exists; folder = folder.Parent)
            _firstFolderMade = folder;
        dir.Create();
    }

    public void Add(string fileName, byte[] content, bool replaceExisting)
    {
        var target = Path.Join(_dir.FullName, fileName);
        var temporary = Path.Join(_dir.FullName, $".{fileName}.{Guid.NewGuid():N}.tmp");
        _files.Add((temporary, target, replaceExisting));

        // the new file gets the access rights of the file it replaces, from the start. On Windows, File.Replace
        // carries the rights over when the file is put in place.
        if (!OperatingSystem.IsWindows() && File.Exists(target))
        {
            var mode = File.GetUnixFileMode(target);
            using (var stream = new FileStream(temporary, new FileStreamOptions
                       { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = mode }))
                stream.Write(content);
            File.SetUnixFileMode(temporary, mode);
            return;
        }

        File.WriteAllBytes(temporary, content);
    }

    /// <summary>
    /// Puts the files of every export in place. When one file cannot be put in place, every file already replaced
    /// gets its earlier content back, every temporary file is removed, and the failure is thrown.
    /// </summary>
    public static void ReplaceAll(IReadOnlyList<StagedCohortExport> exports)
    {
        try
        {
            foreach (var export in exports)
                export.PutInPlace();
        }
        catch
        {
            // newest first, so a folder that two exports share goes after both have left it
            foreach (var export in exports.Reverse())
                export.PutBack();
            foreach (var export in exports.Reverse())
                export.Discard();
            throw;
        }

        foreach (var export in exports)
            export.RemoveWhatWasKeptAside();
    }

    private void PutInPlace()
    {
        foreach (var (temporary, target, replaceExisting) in _files)
        {
            if (replaceExisting && File.Exists(target))
            {
                // recorded before the replace: on Windows a replace that fails half-way can leave the earlier file
                // only under the kept-aside name
                var keptAside = Path.Join(_dir.FullName, $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.old.tmp");
                _inPlace.Add((target, keptAside, false));
                _replaceFile(temporary, target, keptAside);
                _inPlace[^1] = (target, keptAside, true);
                continue;
            }

            try
            {
                // never over an existing file: a requirement that a person saved in the meantime stays
                File.Move(temporary, target, false);
                _inPlace.Add((target, null, true));
            }
            catch (IOException) when (!replaceExisting && File.Exists(target))
            {
                File.Delete(temporary);
            }
        }
    }

    // best effort, newest first: a file that cannot be put back is left as it is
    private void PutBack()
    {
        foreach (var (target, keptAside, replaced) in Enumerable.Reverse(_inPlace))
            try
            {
                if (keptAside == null)
                    File.Delete(target);
                else if (replaced || !File.Exists(target))
                    File.Move(keptAside, target, true);
                else if (File.Exists(keptAside))
                    File.Delete(keptAside);
            }
            catch (Exception)
            {
                // the failure that started the put-back is the one to report
            }

        _inPlace.Clear();
    }

    private void RemoveWhatWasKeptAside()
    {
        foreach (var (_, keptAside, _) in _inPlace)
            if (keptAside != null)
                DeleteIfThere(keptAside);
    }

    // The export is already decided when this runs, so a file that cannot be deleted must not turn a finished export
    // into a failure, or hide the failure that stopped one.
    private static void DeleteIfThere(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception)
        {
            // a temporary file is left; its name starts with a dot and ends in .tmp
        }
    }

    /// <summary>Removes the temporary files, and every folder this export made that is empty.</summary>
    public void Discard()
    {
        foreach (var (temporary, _, _) in _files)
            DeleteIfThere(temporary);

        if (_firstFolderMade == null)
            return;

        try
        {
            for (var folder = _dir; folder != null; folder = folder.Parent)
            {
                folder.Refresh();
                if (!folder.Exists || folder.EnumerateFileSystemInfos().Any())
                    return;
                folder.Delete();
                if (folder.FullName == _firstFolderMade.FullName)
                    return;
            }
        }
        catch (Exception)
        {
            // an empty folder is left
        }
    }
}
