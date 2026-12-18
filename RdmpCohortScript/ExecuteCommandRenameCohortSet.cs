// Renames a cohort set. RDMP names every set cic_<cohort id>_<name>, and the prefix matters: RDMP selects all
// of a set's columns only when its name starts with cic_. So the command keeps the prefix of the set's own
// cohort and changes only the rest. A plain Set of Name would need the cohort's id, which a script does not know.
//
// The rest may itself start with cic_. RDMP makes such names: a set of a cloned cohort is called
// cic_<clone id>_cic_<first cohort id>_<name>. The command keeps the name it is given and puts one prefix in front.
//
// When another set already has the name, the set gets the name with " (Copy 1)" at its end, as RDMP does when a
// person types a taken name. So two sets never share a name, and a build does not stop on one.
//
//   rdmp cmd RenameCohortSet AggregateConfiguration:40 "Prescribed near an admission"

using System;
using System.Linq;
using Rdmp.Core.CommandExecution;
using Rdmp.Core.Curation.Data;
using Rdmp.Core.Curation.Data.Aggregation;
using Rdmp.Core.Curation.Data.Cohort;

namespace RdmpCohortScript;

public class ExecuteCommandRenameCohortSet : CohortScriptCommand
{
    private readonly AggregateConfiguration _set;
    private readonly CohortIdentificationConfiguration _cic;
    private readonly string _fullName;

    public ExecuteCommandRenameCohortSet(IBasicActivateItems activator,
        [DemandsInitialization("The set to rename")]
        AggregateConfiguration set,
        [DemandsInitialization("The new name, without RDMP's cic_<id>_ prefix. When another set already has the name, the set gets it with (Copy 1) at the end.")]
        string name) : base(activator)
    {
        _set = set;
        _cic = set?.GetCohortIdentificationConfigurationIfAny();

        if (set == null || _cic == null)
        {
            Refuse(set == null ? CohortScriptRefusal.MissingArgument : CohortScriptRefusal.NotInACohort,
                "Give a set that belongs to a cohort.");
            return;
        }

        if (RefuseIfReadOnly(set, $"set {set.ID}"))
            return;

        // An empty name, or one of spaces only, is allowed: RDMP itself keeps a set that is called cic_<id>_ and
        // nothing more, and an export of such a cohort must rebuild.
        if (name == null)
        {
            Refuse(CohortScriptRefusal.EmptyName, $"Give a new name for set {set.ID}.");
            return;
        }

        // like RDMP, the command looks at every aggregate of the catalogue database, also one that is in no cohort
        // tree
        var prefix = _cic.GetNamingConventionPrefixForConfigurations();
        var taken = activator.RepositoryLocator.CatalogueRepository.GetAllObjects<AggregateConfiguration>()
            .Where(a => a.ID != set.ID).Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        NameGiven = CohortSetNames.Free(name, n => taken.Contains($"{prefix}{n}"));
        NameWasTaken = NameGiven != name;
        _fullName = $"{prefix}{NameGiven}";

        // SQL Server would stop the save with an error about truncated data, and the memory repository would keep a
        // name that the database cannot hold
        if (_fullName.Length > CohortSetNames.MaxLength)
            Refuse(CohortScriptRefusal.SetNameTooLong,
                $"The new name of set {set.ID} is too long. With RDMP's prefix {prefix}{(NameWasTaken ? " and the copy number that a taken name gets" : "")}, it has {_fullName.Length} characters, and RDMP stores at most {CohortSetNames.MaxLength}. Give a name that is at least {_fullName.Length - CohortSetNames.MaxLength} character(s) shorter.");
    }

    /// <summary>The name the set gets, without RDMP's prefix. It ends in "(Copy n)" when the name asked for was taken.</summary>
    public string NameGiven { get; }

    /// <summary>True when another set already had the name asked for.</summary>
    public bool NameWasTaken { get; }

    public override void Execute()
    {
        base.Execute();

        // written whole: RDMP's EnsureNamingConvention adds no prefix to a name that already starts with this
        // cohort's own, so a given name of cic_<this cohort's id>_... would lose its first part
        _set.Name = _fullName;
        _set.SaveToDatabase();
    }
}
