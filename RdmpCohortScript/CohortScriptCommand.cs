// Base of the plugin's script commands. A command that refuses to run says why twice: in a message for people,
// and in Refusal, a reason code that code and tests use, so nothing has to parse a message.

using System;
using System.Linq;
using Rdmp.Core.CommandExecution;
using Rdmp.Core.Curation.Data;
using Rdmp.Core.Curation.Data.Cohort;
using Rdmp.Core.DataExport.Data;

namespace RdmpCohortScript;

/// <summary>A plugin command that a build script can use, with a reason code when it refuses to run.</summary>
public abstract class CohortScriptCommand : BasicCommandExecution
{
    /// <summary>Why the command refuses to run, or null when it can run.</summary>
    public CohortScriptRefusal? Refusal { get; private set; }

    protected CohortScriptCommand(IBasicActivateItems activator) : base(activator)
    {
    }

    protected void Refuse(CohortScriptRefusal reason, string message)
    {
        Refusal ??= reason;
        SetImpossible(message);
    }

    /// <summary>
    /// Refuses when RDMP says the object must not change, for example because its cohort is frozen. Returns true
    /// when it refused.
    /// </summary>
    protected bool RefuseIfReadOnly(IMightBeReadOnly target, string description)
    {
        if (target == null || !target.ShouldBeReadOnly(GetType().Name, out var why))
            return false;

        Refuse(CohortScriptRefusal.ReadOnly, $"Cannot change {description}: {why}");
        return true;
    }

    /// <summary>
    /// Refuses a catalogue that a cohort cannot use: an internal dataset, or a project-specific catalogue when
    /// the cohort is not linked to that catalogue's project. Returns true when it refused.
    /// </summary>
    /// <remarks>
    /// RDMP's own add-catalogue command asks the catalogue for its project through the repository the catalogue
    /// was loaded from. A catalogue loaded from a database catalogue repository has no data export repository, so
    /// RDMP's check passes silently. This check asks the platform's data export repository instead.
    /// </remarks>
    /// <summary>
    /// Refuses when RDMP could not store the first name of a new set of the catalogue. RDMP calls the set
    /// "People in &lt;catalogue&gt;", with its prefix and a copy number when the name is taken, and saves that
    /// name at once. SQL Server stops such a save with an error, after RDMP has made part of the set.
    /// </summary>
    protected bool RefuseAFirstNameRdmpCannotStore(Catalogue catalogue, CohortIdentificationConfiguration cic)
    {
        if (cic == null)
            return false;

        var prefix = cic.GetNamingConventionPrefixForConfigurations();
        var taken = BasicActivator.RepositoryLocator.CatalogueRepository.GetAllObjects<Rdmp.Core.Curation.Data.Aggregation.AggregateConfiguration>()
            .Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        var plain = CohortSetNames.FirstName(catalogue);
        var first = CohortSetNames.Free(plain, n => taken.Contains($"{prefix}{n}"));
        var length = prefix.Length + first.Length;
        if (length <= CohortSetNames.MaxLength)
            return false;

        var lead = $"RDMP calls a new set \"People in <catalogue name>\"{(first != plain ? " with a copy number, because another set has that name" : "")}. For catalogue {catalogue.ID} in cohort {cic.ID} the name has {length} characters with RDMP's prefix {prefix}, and RDMP stores at most {CohortSetNames.MaxLength}.";
        Refuse(CohortScriptRefusal.SetNameTooLong, first != plain && prefix.Length + plain.Length <= CohortSetNames.MaxLength
            ? $"{lead} Give the set that has the name without a copy number another name first."
            : $"{lead} The cohort can use the catalogue only when the catalogue's name is at least {prefix.Length + plain.Length - CohortSetNames.MaxLength} character(s) shorter.");
        return true;
    }

    protected bool RefuseCatalogueTheCohortCannotUse(Catalogue catalogue, CohortIdentificationConfiguration cic)
    {
        if (catalogue.IsInternalDataset)
        {
            Refuse(CohortScriptRefusal.InternalDataset,
                $"Catalogue {catalogue.ID} \"{catalogue.Name}\" is an internal dataset, which a cohort cannot use.");
            return true;
        }

        var dataExport = BasicActivator.RepositoryLocator.DataExportRepository;
        if (dataExport == null || cic == null)
            return false;

        var catalogueProjects = dataExport.GetAllObjectsWhere<ExtractableDataSet>("Catalogue_ID", catalogue.ID)
            .SelectMany(eds => eds.Projects).ToArray();
        if (catalogueProjects.Length == 0)
            return false;

        var cohortProjects = dataExport
            .GetAllObjectsWhere<ProjectCohortIdentificationConfigurationAssociation>("CohortIdentificationConfiguration_ID", cic.ID)
            .Select(a => a.Project_ID).ToHashSet();
        if (catalogueProjects.Any(p => cohortProjects.Contains(p.ID)))
            return false;

        var projects = string.Join(", ", catalogueProjects.Select(p => $"{p.ID} \"{p.Name}\""));
        Refuse(CohortScriptRefusal.ProjectNotLinked,
            $"Catalogue {catalogue.ID} \"{catalogue.Name}\" is specific to project {projects}, but cohort {cic.ID} " +
            $"\"{cic.Name}\" is not linked to it. Link the cohort to the project first (LinkCohortToProject).");
        return true;
    }
}

/// <summary>Why a plugin script command refused to run.</summary>
public enum CohortScriptRefusal
{
    /// <summary>A required object was not given.</summary>
    MissingArgument,

    /// <summary>The name given beside an id differs from the object's current name.</summary>
    NameMismatch,

    /// <summary>RDMP says the object must not change, for example because its cohort is frozen.</summary>
    ReadOnly,

    /// <summary>The catalogue is an internal dataset.</summary>
    InternalDataset,

    /// <summary>The catalogue is project-specific and the cohort is not linked to its project.</summary>
    ProjectNotLinked,

    /// <summary>RDMP's own command refused, for a reason the message gives.</summary>
    RdmpRefused,

    /// <summary>The catalogue is served by an API, so it has no identifier column a script can name.</summary>
    ApiCatalogue,

    /// <summary>The catalogue has no identifier column.</summary>
    NoIdentifierColumn,

    /// <summary>The catalogue has several identifier columns and none was named.</summary>
    AmbiguousIdentifierColumn,

    /// <summary>The catalogue has no identifier column of the given name.</summary>
    UnknownIdentifierColumn,

    /// <summary>The catalogue has no column of the given name.</summary>
    UnknownColumn,

    /// <summary>A column is listed twice, or is the identifier column.</summary>
    DuplicateColumn,

    /// <summary>An extra column of a patient index table is itself an identifier column.</summary>
    IdentifierAsExtraColumn,

    /// <summary>The set belongs to no cohort.</summary>
    NotInACohort,

    /// <summary>The set and the patient index table belong to different cohorts.</summary>
    DifferentCohorts,

    /// <summary>The set is the patient index table it would join.</summary>
    JoinsItself,

    /// <summary>The set already joins a patient index table.</summary>
    AlreadyJoinsATable,

    /// <summary>The set already has a forced join to the table.</summary>
    AlreadyForcedJoin,

    /// <summary>The cohort is already linked to the project.</summary>
    AlreadyLinked,

    /// <summary>A parameter can go only on a cohort, a set or a filter.</summary>
    NotAParameterOwner,

    /// <summary>The parameter name does not start with @.</summary>
    BadParameterName,

    /// <summary>The declaration does not declare the parameter name given.</summary>
    DeclarationMismatch,

    /// <summary>A warning of the check of an authored script: RDMP reserves the parameter name and marks the parameter as a problem.</summary>
    ReservedParameterName,

    /// <summary>The owner already has a parameter of that name.</summary>
    DuplicateParameter,

    /// <summary>No new name was given.</summary>
    EmptyName,

    /// <summary>
    /// No longer given. RenameCohortSet used to refuse a name another set had. It now adds a copy number to the
    /// name. The value stays so that every later reason keeps its number.
    /// </summary>
    [Obsolete("No command gives this reason any more. RenameCohortSet adds a copy number to a taken name.")]
    NameTaken,

    /// <summary>The number of rows to keep is less than 1.</summary>
    BadRowCount,

    /// <summary>The order-by column belongs to another set.</summary>
    OrderByOtherSet,

    /// <summary>Export: the cohort has no root container.</summary>
    NoRootContainer,

    /// <summary>Export: a set selects columns other than its identifier column.</summary>
    ExtraColumnsOnSet,

    /// <summary>Export: a patient index table column name contains a comma.</summary>
    CommaInColumnName,

    /// <summary>Export: a column name cannot be part of a handle, because it contains a space, a quote or a dot.</summary>
    ColumnNameNotUsableInHandle,

    /// <summary>Export: a set has a pivot.</summary>
    PivotOnSet,

    /// <summary>Export: a set has a date axis.</summary>
    DateAxisOnSet,

    /// <summary>Export: a set's column is no longer in its catalogue.</summary>
    DimensionWithoutColumn,

    /// <summary>Export: SQL already contains the text {$, which the script uses for markers.</summary>
    MarkerTextInSql,

    /// <summary>Export: a set has more than one identifier column.</summary>
    TooManyIdentifierColumns,

    /// <summary>Export: a patient index table uses one catalogue column for two of its outputs.</summary>
    RepeatedSourceColumn,

    /// <summary>A patient index table cannot itself join a patient index table.</summary>
    JoinFromAPatientIndexTable,

    /// <summary>Script: the file is not YAML, or a value is not double-quoted.</summary>
    NotStrictYaml,

    /// <summary>Script: the file is not format 1, or has no Commands list.</summary>
    NotFormat1,

    /// <summary>Script: a line cannot be split into a command, arguments and handles.</summary>
    UnparseableLine,

    /// <summary>Script: the first line does not create the cohort, or another line does.</summary>
    CreateLineNotFirst,

    /// <summary>Script: a cohort with the new name already exists.</summary>
    CohortNameTaken,

    /// <summary>Script: the command is not one a build script may use.</summary>
    UnknownCommand,

    /// <summary>Script: the line has the wrong number of arguments.</summary>
    WrongArgumentCount,

    /// <summary>Script: the line binds the wrong number of handles.</summary>
    WrongHandleCount,

    /// <summary>Script: a handle is malformed, or has the wrong role for where it is used.</summary>
    BadHandle,

    /// <summary>Script: two lines create the same handle.</summary>
    HandleCreatedTwice,

    /// <summary>Script: a handle is used before the line that creates it.</summary>
    HandleUsedBeforeCreated,

    /// <summary>Script: a line refers by id to an object it should refer to by handle.</summary>
    IdInsteadOfHandle,

    /// <summary>Script: a reference to an existing object is not written Type:id.</summary>
    BadReference,

    /// <summary>Script: a reference to an existing object gives no name.</summary>
    MissingName,

    /// <summary>Script: an existing object the script names does not exist.</summary>
    ReferenceNotFound,

    /// <summary>Script: Set changes a property a build script may not set.</summary>
    PropertyNotAllowed,

    /// <summary>Script: an argument is not of the kind its position holds (handle, reference, text, SQL or word).</summary>
    WrongArgumentKind,

    /// <summary>Script: an entry of the Commands list is not a quoted line.</summary>
    NotALine,

    /// <summary>Script: a project-specific catalogue is used before the script links the cohort to its project.</summary>
    ProjectNotLinkedInScript,

    /// <summary>
    /// Script: a filter uses a parameter that no line declares where RDMP gives it to the filter: the cohort, the
    /// filter's set or one of its filters, or a patient index table the set joins.
    /// </summary>
    ParameterNotDeclared,

    /// <summary>Check of an authored script (a warning): a line leaves out a catalogue's mandatory filters.</summary>
    MandatoryFiltersLeftOut,

    /// <summary>
    /// Script: AddNewFilterContainer on a set that already has a top filter container, made by an earlier line or
    /// by copying the catalogue's mandatory filters. UseTopFilterContainer binds the container the set has.
    /// </summary>
    TopFilterContainerExists,

    /// <summary>
    /// Check (a warning): a SetTopX line. RDMP 9.3.0 builds a cohort set's Top X without an ORDER BY, so the
    /// patients it keeps are not fixed, whatever column the line gives.
    /// </summary>
    TopXNotFixed,

    /// <summary>Bulk export: the list of cohorts and folders cannot be used.</summary>
    BadExportList,

    /// <summary>
    /// Export: the folder holds the build script of another cohort, or one that does not say which cohort it came
    /// from. Writing would leave that cohort's requirement beside this cohort's script.
    /// </summary>
    FolderHoldsAnotherExport,

    /// <summary>Script: a line uses a handle whose object an earlier Delete line removes.</summary>
    HandleUsedAfterDelete,

    /// <summary>Script: SQL of a set uses the {$j} marker of a patient index table the set does not join.</summary>
    MarkerForTableNotJoined,

    /// <summary>
    /// Script: a forced join to a table that has no columns, or no join (JoinInfo) to any other table of the set's
    /// query, so RDMP cannot build the query.
    /// </summary>
    ForcedJoinWithoutJoin,

    /// <summary>Script: two AddCohortParameter lines declare the same parameter on one owner.</summary>
    ParameterDeclaredTwice,

    /// <summary>Rebuild: RDMP refused to run a line.</summary>
    LineRefused,

    /// <summary>Rebuild: a line failed with an error.</summary>
    LineFailed,

    /// <summary>Rebuild: a line ran but did not make the change it should.</summary>
    LineHadNoEffect,

    // A new reason goes at the end, so that the reasons before it keep their numbers for code built against an
    // earlier version.

    /// <summary>A warning of the check: a line gives a set a name that another set has, so the build adds "(Copy 1)" to it.</summary>
    SetNameRepeated,

    /// <summary>
    /// A set's name, with RDMP's cic_&lt;id&gt;_ prefix and any copy number, is longer than the 500 characters RDMP
    /// stores.
    /// </summary>
    SetNameTooLong,

    /// <summary>Export: a file of an earlier export in the folder is read-only, or a folder has its name, so the export cannot replace it.</summary>
    ExportFileCannotBeReplaced,

    /// <summary>Export: the cohort holds half a character pair (a lone surrogate), which a file cannot hold.</summary>
    TextCannotBeWritten,

    /// <summary>Script: a Delete line removes a container that holds a set, which RDMP would leave outside the cohort.</summary>
    DeleteLeavesASetBehind
}
