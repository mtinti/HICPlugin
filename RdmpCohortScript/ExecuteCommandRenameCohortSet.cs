// Renames a cohort set. RDMP names every set cic_<cohort id>_<name>, and the prefix matters: RDMP selects all
// of a set's columns only when its name starts with cic_. So the command keeps the prefix of the set's own
// cohort and changes only the rest. A plain Set of Name would need the cohort's id, which a script does not know.
//
// The rest may itself start with cic_. RDMP makes such names: a set of a cloned cohort is called
// cic_<clone id>_cic_<first cohort id>_<name>. The command keeps the name it is given and puts one prefix in front.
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
        [DemandsInitialization("The new name, without RDMP's cic_<id>_ prefix")]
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

        if (string.IsNullOrWhiteSpace(name))
        {
            Refuse(CohortScriptRefusal.EmptyName, $"Give a new name for set {set.ID}.");
            return;
        }

        // RDMP adds "(Copy 1)" when any aggregate in the catalogue already has the name, also one that is in no
        // cohort tree; refusing keeps the name the script gives
        _fullName = $"{_cic.GetNamingConventionPrefixForConfigurations()}{name}";
        var taken = activator.RepositoryLocator.CatalogueRepository.GetAllObjects<AggregateConfiguration>()
            .FirstOrDefault(a => a.ID != set.ID && a.Name == _fullName);
        if (taken != null)
            Refuse(CohortScriptRefusal.NameTaken,
                $"Aggregate {taken.ID} is already called \"{_fullName}\", and RDMP needs the name to be unique. Give set {set.ID} another name, or rename or delete aggregate {taken.ID}.");
    }

    public override void Execute()
    {
        base.Execute();

        // written whole: RDMP's EnsureNamingConvention adds no prefix to a name that already starts with this
        // cohort's own, so a given name of cic_<this cohort's id>_... would lose its first part
        _set.Name = _fullName;
        _set.SaveToDatabase();
    }
}
