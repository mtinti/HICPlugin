// Exports a cohort identification configuration as three text files that hold no patient data:
//   <out>/<cohort>/requirement.md   <out>/<cohort>/build.script.yaml   <out>/<cohort>/catalogue-manifest.yaml
//
// build.script.yaml is a format 1 build script (COHORT-SCRIPT-FORMAT.md) that ExecuteCommandBuildCohortFromScript
// runs to build an identical cohort. catalogue-manifest.yaml lists the catalogues, tables and projects the script
// refers to. requirement.md is a placeholder for a requirement written by hand, and is never replaced. The export
// refuses a folder that holds another cohort's export, so a requirement never ends up beside another script.

using System;
using System.IO;
using System.Linq;
using System.Text;
using Rdmp.Core.CommandExecution;
using Rdmp.Core.Curation.Data;
using Rdmp.Core.Curation.Data.Cohort;

namespace RdmpCohortScript;

public class ExecuteCommandExportCohortAsScript : BasicCommandExecution
{
    private readonly CohortIdentificationConfiguration _cic;
    private readonly DirectoryInfo _outDir;

    public ExecuteCommandExportCohortAsScript(IBasicActivateItems activator,
        [DemandsInitialization("The cohort to export")]
        CohortIdentificationConfiguration cic,
        [DemandsInitialization(
            "Folder to write the export into. If not given, the GUI asks for one and the command line uses the current directory.")]
        DirectoryInfo toDir = null) : base(activator)
    {
        _cic = cic;
        _outDir = toDir;

        if (_cic == null)
            SetImpossible("Select a cohort to export.");
    }

    public override void Execute()
    {
        base.Execute();

        var outDir = _outDir;
        if (outDir == null)
        {
            if (BasicActivator.IsInteractive)
            {
                outDir = BasicActivator.SelectDirectory("Choose the folder to export the build script into");
                if (outDir == null)
                    return;
            }
            else
            {
                outDir = new DirectoryInfo(Environment.CurrentDirectory);
            }
        }

        var files = new CohortExportFiles(_cic, BasicActivator.RepositoryLocator);
        var dir = new DirectoryInfo(Path.Join(outDir.FullName, Sanitise(_cic.Name)));
        if (files.OtherExportIn(dir) is { } other)
            throw new CohortScriptExportException(CohortScriptRefusal.FolderHoldsAnotherExport, other);

        // the command line replaces an earlier export without asking, so scripts can re-export
        if (BasicActivator.IsInteractive && CohortExportFiles.WouldReplace(dir) &&
            !BasicActivator.YesNo(
                $"The folder {dir.FullName} already holds an export of this cohort. Replace its build script and catalogue manifest? The requirement file is kept.",
                "Replace export"))
            return;

        files.WriteTo(dir);
        BasicActivator.Show($"Exported cohort {_cic.ID} \"{_cic.Name}\" to {dir.FullName}" +
                            string.Concat(files.Notes.Select(n => $"{Environment.NewLine}{n}")));
    }

    private static string Sanitise(string name)
    {
        var sb = new StringBuilder();
        foreach (var c in name)
            sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
        return sb.ToString();
    }
}
