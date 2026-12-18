// Copyright (c) The University of Dundee 2024-2024
// This file is part of the Research Data Management Platform (RDMP).
// RDMP is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.
// RDMP is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details.
// You should have received a copy of the GNU General Public License along with RDMP. If not, see <https://www.gnu.org/licenses/>.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Rdmp.Core.Curation.Data;
using Rdmp.Core.Curation.Data.Aggregation;
using Rdmp.Core.Curation.Data.Cohort;
using Rdmp.Core.Curation.Data.Cohort.Joinables;
using Rdmp.Core.DataExport.Data;
using Rdmp.Core.CohortCreation.Execution;
using Rdmp.Core.CommandExecution.AtomicCommands;
using RdmpCohortScript;
using Tests.Common;

namespace HICPluginTests;

/// <summary>
/// The plugin's script commands, each run as a typed line: by name, with text arguments, through RDMP's command
/// invoker, with an interactive activator that refuses every prompt. Refusals are checked by their reason code.
/// </summary>
internal class CohortScriptCommandTests : UnitTests
{
    private Catalogue _catalogue;
    private ExtractionInformation _identifier;
    private ExtractionInformation _other;
    private CohortIdentificationConfiguration _cic;
    private CohortAggregateContainer _root;
    private PromptRefusingActivator _activator;

    [SetUp]
    public void MakeCohort()
    {
        _catalogue = MakeCatalogue("Commands catalogue", out _identifier, out _other);
        _cic = new CohortIdentificationConfiguration(Repository, $"Commands {Guid.NewGuid():N}");
        _cic.CreateRootContainerIfNotExists();
        _root = _cic.RootCohortAggregateContainer;
        _activator = new PromptRefusingActivator(RepositoryLocator);
    }

    // ---- AddCatalogueToCohortSet

    [Test]
    public void AddCatalogueToCohortSetMakesASetThroughTheNamedIdentifierColumn()
    {
        MarkOtherColumnAsIdentifier();

        var result = Run("AddCatalogueToCohortSet", $"CohortAggregateContainer:{_root.ID}",
            $"Catalogue:{_catalogue.ID}", _catalogue.Name, _other.GetRuntimeName(), "false");

        var set = _root.GetAggregateConfigurations().Single();
        Assert.Multiple(() =>
        {
            Assert.That(result.Completed, Is.True, $"The line should complete. RDMP said: {result.ImpossibleReason}");
            Assert.That(_activator.Prompts, Is.Empty,
                "The command should not ask which identifier column to use when the line names it.");
            Assert.That(set.AggregateDimensions.Single().ExtractionInformation.ID, Is.EqualTo(_other.ID),
                "The set should use the second identifier column, as the line says.");
        });
    }

    [Test]
    public void AddCatalogueToCohortSetRefusesToGuessBetweenTwoIdentifierColumns()
    {
        MarkOtherColumnAsIdentifier();

        var result = Run("AddCatalogueToCohortSet", $"CohortAggregateContainer:{_root.ID}",
            $"Catalogue:{_catalogue.ID}", _catalogue.Name, "null", "false");

        AssertRefused(result, CohortScriptRefusal.AmbiguousIdentifierColumn);
        Assert.That(result.ImpossibleReason, Does.Contain(_other.GetRuntimeName()),
            "The message should name the identifier columns to choose from.");
    }

    [Test]
    public void AddCatalogueToCohortSetRefusesACatalogueWithNoIdentifierColumn()
    {
        _identifier.IsExtractionIdentifier = false;
        _identifier.SaveToDatabase();

        var result = Run("AddCatalogueToCohortSet", $"CohortAggregateContainer:{_root.ID}",
            $"Catalogue:{_catalogue.ID}", _catalogue.Name, "null", "false");

        AssertRefused(result, CohortScriptRefusal.NoIdentifierColumn);
    }

    [Test]
    public void AddCatalogueToCohortSetRefusesACatalogueServedByAnApi()
    {
        _catalogue.Name = $"{PluginCohortCompiler.ApiPrefix}Some API";
        _catalogue.SaveToDatabase();

        var result = Run("AddCatalogueToCohortSet", $"CohortAggregateContainer:{_root.ID}",
            $"Catalogue:{_catalogue.ID}", "null", "null", "false");

        AssertRefused(result, CohortScriptRefusal.ApiCatalogue);
    }

    [Test]
    public void AddCatalogueToCohortSetLeavesMandatoryFiltersOutWhenTheLineSaysFalse()
    {
        MakeMandatoryFilter();

        Run("AddCatalogueToCohortSet", $"CohortAggregateContainer:{_root.ID}", $"Catalogue:{_catalogue.ID}",
            _catalogue.Name, "null", "false");

        var set = _root.GetAggregateConfigurations().Single();
        Assert.That(set.RootFilterContainer?.GetFilters() ?? Array.Empty<IFilter>(), Is.Empty,
            "With false, the set should not get the catalogue's mandatory filter.");
    }

    [Test]
    public void AddCatalogueToCohortSetCopiesMandatoryFiltersWhenTheLineSaysTrue()
    {
        MakeMandatoryFilter();

        Run("AddCatalogueToCohortSet", $"CohortAggregateContainer:{_root.ID}", $"Catalogue:{_catalogue.ID}",
            _catalogue.Name, "null", "true");

        var set = _root.GetAggregateConfigurations().Single();
        Assert.That(set.RootFilterContainer?.GetFilters().Select(f => f.WhereSQL), Is.EqualTo(new[] { "age >= 18" }),
            "With true, the set should get the catalogue's mandatory filter.");
    }

    [Test]
    public void AddCatalogueToCohortSetRefusesAnIdWhoseNameDiffers()
    {
        var result = Run("AddCatalogueToCohortSet", $"CohortAggregateContainer:{_root.ID}",
            $"Catalogue:{_catalogue.ID}", "Another catalogue", "null", "false");

        AssertRefused(result, CohortScriptRefusal.NameMismatch);
        Assert.Multiple(() =>
        {
            Assert.That(result.ImpossibleReason, Does.Contain("\"Another catalogue\"").And.Contain($"\"{_catalogue.Name}\""),
                "The message should give the name in the script and the catalogue's current name.");
            Assert.That(_root.GetAggregateConfigurations(), Is.Empty, "No set should be made.");
        });
    }

    [Test]
    public void AddCatalogueToCohortSetSkipsTheNameCheckWhenTheNameIsNull()
    {
        var result = Run("AddCatalogueToCohortSet", $"CohortAggregateContainer:{_root.ID}",
            $"Catalogue:{_catalogue.ID}", "null", "null", "false");

        Assert.That(result.Completed, Is.True, $"A typed line may give null for the name. RDMP said: {result.ImpossibleReason}");
    }

    // ---- AddPatientIndexTable and UsePatientIndexTable

    [Test]
    public void AddPatientIndexTableMakesAJoinableWithTheIdentifierAndTheExtraColumns()
    {
        var result = Run("AddPatientIndexTable", $"CohortIdentificationConfiguration:{_cic.ID}",
            $"Catalogue:{_catalogue.ID}", _catalogue.Name, "null", _other.GetRuntimeName(), "false");

        var joinable = _cic.GetAllJoinables().Single();
        var columns = joinable.AggregateConfiguration.AggregateDimensions.Select(d => d.ExtractionInformation.ID);
        Assert.Multiple(() =>
        {
            Assert.That(result.Completed, Is.True, $"The line should complete. RDMP said: {result.ImpossibleReason}");
            Assert.That(_activator.Prompts, Is.Empty, "The command should not ask anything.");
            Assert.That(columns, Is.EquivalentTo(new[] { _identifier.ID, _other.ID }),
                "The patient index table should select the identifier and the extra column.");
            Assert.That(joinable.AggregateConfiguration.Name, Does.StartWith($"cic_{_cic.ID}_"),
                "The table's set should carry its cohort's prefix.");
        });
    }

    [Test]
    public void AddPatientIndexTableRefusesAColumnTheCatalogueDoesNotHave()
    {
        var result = Run("AddPatientIndexTable", $"CohortIdentificationConfiguration:{_cic.ID}",
            $"Catalogue:{_catalogue.ID}", _catalogue.Name, "null", "no_such_column", "false");

        AssertRefused(result, CohortScriptRefusal.UnknownColumn);
        Assert.That(_cic.GetAllJoinables(), Is.Empty, "No patient index table should be made.");
    }

    [Test]
    public void AddPatientIndexTableRefusesASecondIdentifierColumnBeforeMakingAnything()
    {
        MarkOtherColumnAsIdentifier();
        var aggregates = Repository.GetAllObjects<AggregateConfiguration>().Length;
        var dimensions = Repository.GetAllObjects<AggregateDimension>().Length;

        var result = Run("AddPatientIndexTable", $"CohortIdentificationConfiguration:{_cic.ID}",
            $"Catalogue:{_catalogue.ID}", _catalogue.Name, _identifier.GetRuntimeName(), _other.GetRuntimeName(), "false");

        AssertRefused(result, CohortScriptRefusal.IdentifierAsExtraColumn);
        Assert.Multiple(() =>
        {
            Assert.That(Repository.GetAllObjects<AggregateConfiguration>(), Has.Length.EqualTo(aggregates),
                "No set should be left behind.");
            Assert.That(Repository.GetAllObjects<AggregateDimension>(), Has.Length.EqualTo(dimensions),
                "No column should be left behind.");
            Assert.That(_cic.GetAllJoinables(), Is.Empty, "No patient index table should be made.");
        });
    }

    [Test]
    public void UsePatientIndexTableLinksTheSetWithTheGivenJoinType()
    {
        var joinable = AddPatientIndexTable(_cic);
        var set = AddSet();

        var result = Run("UsePatientIndexTable", $"AggregateConfiguration:{set.ID}",
            $"JoinableCohortAggregateConfiguration:{joinable.ID}", "Inner");

        var use = set.PatientIndexJoinablesUsed.Single();
        Assert.Multiple(() =>
        {
            Assert.That(result.Completed, Is.True, $"The line should complete. RDMP said: {result.ImpossibleReason}");
            Assert.That(use.JoinableCohortAggregateConfiguration_ID, Is.EqualTo(joinable.ID));
            Assert.That(use.JoinType, Is.EqualTo(ExtractionJoinType.Inner));
        });
    }

    [Test]
    public void UsePatientIndexTableRefusesATableOfAnotherCohort()
    {
        var other = new CohortIdentificationConfiguration(Repository, $"Other {Guid.NewGuid():N}");
        other.CreateRootContainerIfNotExists();
        var joinable = AddPatientIndexTable(other);
        var set = AddSet();

        var result = Run("UsePatientIndexTable", $"AggregateConfiguration:{set.ID}",
            $"JoinableCohortAggregateConfiguration:{joinable.ID}", "Inner");

        AssertRefused(result, CohortScriptRefusal.DifferentCohorts);
    }

    [Test]
    public void UsePatientIndexTableRefusesASetThatBelongsToNoCohort()
    {
        var joinable = AddPatientIndexTable(_cic);
        var loose = new AggregateConfiguration(Repository, _catalogue, "Not in a cohort");
        _ = new AggregateDimension(Repository, _identifier, loose);

        var result = Run("UsePatientIndexTable", $"AggregateConfiguration:{loose.ID}",
            $"JoinableCohortAggregateConfiguration:{joinable.ID}", "Inner");

        AssertRefused(result, CohortScriptRefusal.NotInACohort);
    }

    [Test]
    public void UsePatientIndexTableRefusesAPatientIndexTableAsTheJoiningSet()
    {
        var first = AddPatientIndexTable(_cic);
        var second = AddPatientIndexTable(_cic);

        var result = Run("UsePatientIndexTable", $"AggregateConfiguration:{second.AggregateConfiguration_ID}",
            $"JoinableCohortAggregateConfiguration:{first.ID}", "Inner");

        AssertRefused(result, CohortScriptRefusal.JoinFromAPatientIndexTable);
    }

    [Test]
    public void UsePatientIndexTableRefusesASecondTableForTheSameSet()
    {
        var first = AddPatientIndexTable(_cic);
        var second = AddPatientIndexTable(_cic);
        var set = AddSet();
        Run("UsePatientIndexTable", $"AggregateConfiguration:{set.ID}", $"JoinableCohortAggregateConfiguration:{first.ID}", "Inner");

        var result = Run("UsePatientIndexTable", $"AggregateConfiguration:{set.ID}",
            $"JoinableCohortAggregateConfiguration:{second.ID}", "Inner");

        AssertRefused(result, CohortScriptRefusal.AlreadyJoinsATable);
    }

    // ---- AddForcedJoin

    [Test]
    public void AddForcedJoinForcesTheTableIntoTheSetsQuery()
    {
        var set = AddSet();
        var table = WhenIHaveA<TableInfo>();

        var result = Run("AddForcedJoin", $"AggregateConfiguration:{set.ID}", $"TableInfo:{table.ID}", table.Name);

        Assert.Multiple(() =>
        {
            Assert.That(result.Completed, Is.True, $"The line should complete. RDMP said: {result.ImpossibleReason}");
            Assert.That(SavedForcedJoins.Of(set).Select(t => t.ID), Is.EqualTo(new[] { table.ID }), "The set should have one saved forced join, to the table.");
        });
    }

    [Test]
    public void AddForcedJoinRefusesAnIdWhoseNameDiffers()
    {
        var set = AddSet();
        var table = WhenIHaveA<TableInfo>();

        var result = Run("AddForcedJoin", $"AggregateConfiguration:{set.ID}", $"TableInfo:{table.ID}", "[Other]..[Table]");

        AssertRefused(result, CohortScriptRefusal.NameMismatch);
        Assert.That(SavedForcedJoins.Of(set), Is.Empty, "No forced join should be made.");
    }

    [Test]
    public void AddForcedJoinRefusesASecondJoinToTheSameTable()
    {
        var set = AddSet();
        var table = WhenIHaveA<TableInfo>();
        Run("AddForcedJoin", $"AggregateConfiguration:{set.ID}", $"TableInfo:{table.ID}", table.Name);

        var result = Run("AddForcedJoin", $"AggregateConfiguration:{set.ID}", $"TableInfo:{table.ID}", table.Name);

        AssertRefused(result, CohortScriptRefusal.AlreadyForcedJoin);
    }

    // ---- LinkCohortToProject

    [Test]
    public void LinkCohortToProjectLinksTheCohortOnceOnly()
    {
        var project = WhenIHaveA<Project>();

        var first = Run("LinkCohortToProject", $"CohortIdentificationConfiguration:{_cic.ID}", $"Project:{project.ID}",
            project.Name);
        var second = Run("LinkCohortToProject", $"CohortIdentificationConfiguration:{_cic.ID}", $"Project:{project.ID}",
            project.Name);

        var links = RepositoryLocator.DataExportRepository
            .GetAllObjectsWhere<ProjectCohortIdentificationConfigurationAssociation>("CohortIdentificationConfiguration_ID", _cic.ID);
        Assert.Multiple(() =>
        {
            Assert.That(first.Completed, Is.True, $"The first line should complete. RDMP said: {first.ImpossibleReason}");
            Assert.That(links.Select(l => l.Project_ID), Is.EqualTo(new[] { project.ID }), "The cohort should be linked to the project.");
        });
        AssertRefused(second, CohortScriptRefusal.AlreadyLinked);
    }

    // ---- AddCohortParameter

    [Test]
    public void AddCohortParameterAddsAParameterToACohortWithNoSetsToASetAndToAFilter()
    {
        var onCohort = Run("AddCohortParameter", $"CohortIdentificationConfiguration:{_cic.ID}", "@studyStart",
            "DECLARE @studyStart AS date", "'2015-01-01'", "Start of the study");
        var set = AddSet();
        var onSet = Run("AddCohortParameter", $"AggregateConfiguration:{set.ID}", "@window", "DECLARE @window AS int",
            "90", "null");
        var filter = AddFilter(set, "code = @code");
        var onFilter = Run("AddCohortParameter", $"AggregateFilter:{filter.ID}", "@code",
            "DECLARE @code AS varchar(10)", "'E11%'", "null");

        var cohortParameter = _cic.GetAllParameters().Single();
        var setParameter = Repository.GetAllObjects<AnyTableSqlParameter>()
            .Single(p => p.ReferencedObjectType == nameof(AggregateConfiguration) && p.ReferencedObjectID == set.ID);
        var filterParameter = filter.GetAllParameters().Single();
        Assert.Multiple(() =>
        {
            Assert.That(new[] { onCohort.Completed, onSet.Completed, onFilter.Completed }, Is.All.True,
                "All three lines should complete.");
            Assert.That((cohortParameter.ParameterName, cohortParameter.Value, cohortParameter.Comment),
                Is.EqualTo(("@studyStart", "'2015-01-01'", "Start of the study")));
            Assert.That((setParameter.ParameterName, setParameter.Value), Is.EqualTo(("@window", "90")));
            Assert.That(filterParameter, Is.InstanceOf<AggregateFilterParameter>());
            Assert.That((filterParameter.ParameterName, filterParameter.Value), Is.EqualTo(("@code", "'E11%'")));
        });
    }

    [Test]
    public void AddCohortParameterRefusesADeclarationOfAnotherName()
    {
        var result = Run("AddCohortParameter", $"CohortIdentificationConfiguration:{_cic.ID}", "@studyStart",
            "DECLARE @other AS date", "'2015-01-01'", "null");

        AssertRefused(result, CohortScriptRefusal.DeclarationMismatch);
        Assert.That(_cic.GetAllParameters(), Is.Empty, "No parameter should be made.");
    }

    // RDMP marks such a parameter as a problem in its tree, but saves it, so cohorts at work have them
    [Test]
    public void AddCohortParameterAcceptsEveryNameThatRdmpReserves()
    {
        foreach (var reserved in AnyTableSqlParameter.ProhibitedParameterNames)
        {
            var result = Run("AddCohortParameter", $"CohortIdentificationConfiguration:{_cic.ID}", reserved.ToLowerInvariant(),
                $"DECLARE {reserved.ToLowerInvariant()} AS int", "1", "null");

            Assert.That(result.Completed, Is.True, $"The line for {reserved} should complete. RDMP said: {result.ImpossibleReason}");
        }

        Assert.That(_cic.GetAllParameters().Select(p => p.ParameterName),
            Is.EquivalentTo(AnyTableSqlParameter.ProhibitedParameterNames.Select(n => n.ToLowerInvariant())),
            "Each reserved name should now be a parameter of the cohort, spelled as the line gave it.");
    }

    [Test]
    public void AddCohortParameterRefusesASecondParameterOfTheSameName()
    {
        Run("AddCohortParameter", $"CohortIdentificationConfiguration:{_cic.ID}", "@studyStart",
            "DECLARE @studyStart AS date", "'2015-01-01'", "null");

        var result = Run("AddCohortParameter", $"CohortIdentificationConfiguration:{_cic.ID}", "@studyStart",
            "DECLARE @studyStart AS date", "'2016-01-01'", "null");

        AssertRefused(result, CohortScriptRefusal.DuplicateParameter);
    }

    // ---- AddChildFilterContainer and SetFilterSource

    [Test]
    public void AddChildFilterContainerAddsAnAndContainerUnderTheGivenOne()
    {
        var set = AddSet();
        var root = (AggregateFilterContainer)set.RootFilterContainer;

        var result = Run("AddChildFilterContainer", $"AggregateFilterContainer:{root.ID}");

        Assert.Multiple(() =>
        {
            Assert.That(result.Completed, Is.True, $"The line should complete. RDMP said: {result.ImpossibleReason}");
            Assert.That(root.GetSubContainers().Single().Operation, Is.EqualTo(FilterContainerOperation.AND));
        });
    }

    [Test]
    public void SetFilterSourceRecordsThePublishedFilterAFilterWasCopiedFrom()
    {
        var set = AddSet();
        var filter = AddFilter(set, "age >= 18");
        var published = new ExtractionFilter(Repository, "Adults only", _other) { WhereSQL = "age >= 18" };
        published.SaveToDatabase();

        var result = Run("SetFilterSource", $"AggregateFilter:{filter.ID}", $"ExtractionFilter:{published.ID}",
            published.Name);

        Assert.Multiple(() =>
        {
            Assert.That(result.Completed, Is.True, $"The line should complete. RDMP said: {result.ImpossibleReason}");
            Assert.That(Repository.GetObjectByID<AggregateFilter>(filter.ID).ClonedFromExtractionFilter_ID,
                Is.EqualTo(published.ID));
        });
    }

    // ---- RenameCohortSet

    [Test]
    public void RenameCohortSetKeepsTheCohortsPrefix()
    {
        var set = AddSet();

        var result = Run("RenameCohortSet", $"AggregateConfiguration:{set.ID}", "Prescribed near an admission");

        Assert.Multiple(() =>
        {
            Assert.That(result.Completed, Is.True, $"The line should complete. RDMP said: {result.ImpossibleReason}");
            Assert.That(Repository.GetObjectByID<AggregateConfiguration>(set.ID).Name,
                Is.EqualTo($"cic_{_cic.ID}_Prescribed near an admission"));
        });
    }

    // RDMP names a set of a cloned cohort cic_<clone id>_cic_<first cohort id>_<name>, so a rebuild must be able
    // to give such a name. The second case is a first cohort whose id happens to be the new cohort's id.
    [TestCase(false, TestName = "RenameCohortSetKeepsANameThatStartsWithAnotherCohortsPrefix")]
    [TestCase(true, TestName = "RenameCohortSetKeepsANameThatStartsWithItsOwnCohortsPrefix")]
    public void RenameCohortSetKeepsANameThatStartsWithAPrefix(bool ownId)
    {
        var set = AddSet();
        var name = $"cic_{(ownId ? _cic.ID : _cic.ID + 1000)}_Old name";

        var result = Run("RenameCohortSet", $"AggregateConfiguration:{set.ID}", name);

        Assert.Multiple(() =>
        {
            Assert.That(result.Completed, Is.True, $"The line should complete. RDMP said: {result.ImpossibleReason}");
            Assert.That(Repository.GetObjectByID<AggregateConfiguration>(set.ID).Name, Is.EqualTo($"cic_{_cic.ID}_{name}"),
                "The command should put one prefix in front of the name it is given.");
        });
    }

    // RDMP does the same when a person types a name that is taken: "(Copy 1)", then "(Copy 2)"
    [Test]
    public void RenameCohortSetAddsCopyToANameAnotherSetOfTheCohortHas()
    {
        var first = AddSet();
        var second = AddSet();
        var third = AddSet();
        Run("RenameCohortSet", $"AggregateConfiguration:{first.ID}", "Same name");

        var result = Run("RenameCohortSet", $"AggregateConfiguration:{second.ID}", "Same name");
        var again = Run("RenameCohortSet", $"AggregateConfiguration:{third.ID}", "Same name");

        Assert.Multiple(() =>
        {
            Assert.That(result.Completed && again.Completed, Is.True, $"Both lines should complete. RDMP said: {result.ImpossibleReason} {again.ImpossibleReason}");
            Assert.That(Repository.GetObjectByID<AggregateConfiguration>(first.ID).Name, Is.EqualTo($"cic_{_cic.ID}_Same name"),
                "The set that had the name first should keep it.");
            Assert.That(Repository.GetObjectByID<AggregateConfiguration>(second.ID).Name, Is.EqualTo($"cic_{_cic.ID}_Same name (Copy 1)"),
                "The second set should get the name with (Copy 1) at the end.");
            Assert.That(Repository.GetObjectByID<AggregateConfiguration>(third.ID).Name, Is.EqualTo($"cic_{_cic.ID}_Same name (Copy 2)"),
                "The third set should get the next free copy number.");
            var command = (ExecuteCommandRenameCohortSet)result.Command;
            Assert.That(command.NameWasTaken, Is.True, "The command should say that the name was taken.");
            Assert.That(command.NameGiven, Is.EqualTo("Same name (Copy 1)"), "The command should say which name the set got.");
        });
    }

    [Test]
    public void RenameCohortSetAddsCopyToANameAnAggregateOutsideTheCohortTreeHas()
    {
        var set = AddSet();
        var loose = new AggregateConfiguration(Repository, _catalogue, $"cic_{_cic.ID}_Requested");
        loose.SaveToDatabase();

        var result = Run("RenameCohortSet", $"AggregateConfiguration:{set.ID}", "Requested");

        Assert.Multiple(() =>
        {
            Assert.That(result.Completed, Is.True, $"The line should complete. RDMP said: {result.ImpossibleReason}");
            Assert.That(Repository.GetObjectByID<AggregateConfiguration>(set.ID).Name, Is.EqualTo($"cic_{_cic.ID}_Requested (Copy 1)"),
                "The set should get the name with (Copy 1) at the end, because RDMP also counts an aggregate that is in no cohort tree.");
        });
    }

    // RDMP stores a set's name in a column of 500 characters, and its cic_<id>_ prefix counts
    [TestCase(0, TestName = "RenameCohortSetAcceptsANameThatJustFitsRdmpsLimit")]
    [TestCase(1, TestName = "RenameCohortSetRefusesANameOneCharacterOverRdmpsLimit")]
    public void RenameCohortSetNameLength(int over)
    {
        var set = AddSet();
        var before = set.Name;
        var name = new string('n', 500 - $"cic_{_cic.ID}_".Length + over);

        var result = Run("RenameCohortSet", $"AggregateConfiguration:{set.ID}", name);

        if (over == 0)
        {
            Assert.That(result.Completed, Is.True, $"A name of 500 characters with its prefix should be accepted. RDMP said: {result.ImpossibleReason}");
            Assert.That(Repository.GetObjectByID<AggregateConfiguration>(set.ID).Name, Is.EqualTo($"cic_{_cic.ID}_{name}"));
            return;
        }

        AssertRefused(result, CohortScriptRefusal.SetNameTooLong);
        Assert.Multiple(() =>
        {
            Assert.That(result.ImpossibleReason, Does.Contain("501 characters").And.Contain("at least 1 character(s) shorter"),
                "The message should give the length and say by how much to shorten the name.");
            Assert.That(Repository.GetObjectByID<AggregateConfiguration>(set.ID).Name, Is.EqualTo(before), "The set should keep its name.");
        });
    }

    [Test]
    public void RenameCohortSetRefusesATakenNameThatIsTooLongForACopyNumberAndAcceptsAShorterOne()
    {
        var first = AddSet();
        var second = AddSet();
        var name = new string('n', 500 - $"cic_{_cic.ID}_".Length);
        Run("RenameCohortSet", $"AggregateConfiguration:{first.ID}", name);

        var result = Run("RenameCohortSet", $"AggregateConfiguration:{second.ID}", name);
        var shorter = Run("RenameCohortSet", $"AggregateConfiguration:{second.ID}", name[..^" (Copy 1)".Length]);

        AssertRefused(result, CohortScriptRefusal.SetNameTooLong);
        Assert.Multiple(() =>
        {
            Assert.That(result.ImpossibleReason, Does.Contain("the copy number").And.Contain("at least 9 character(s) shorter"),
                "The message should say that the copy number made the name too long, and by how much.");
            Assert.That(shorter.Completed, Is.True, $"The message's remedy, a name 9 characters shorter, should work. RDMP said: {shorter.ImpossibleReason}");
        });
    }

    // RDMP saves a new set as "People in <catalogue>", with a copy number when that name is taken. SQL Server stops a
    // save of more than 500 characters after RDMP has made part of the set, so the commands refuse first.
    [TestCase("AddCatalogueToCohortSet")]
    [TestCase("AddPatientIndexTable")]
    public void ASetCommandRefusesAFirstNameRdmpCannotStoreAndMakesNothing(string command)
    {
        // the first set of the catalogue gets exactly 500 characters, so the second, with a copy number, cannot fit
        _catalogue.Name = new string('c', 500 - $"cic_{_cic.ID}_People in ".Length);
        _catalogue.SaveToDatabase();
        string[] Line() => command == "AddCatalogueToCohortSet"
            ? new[] { command, $"CohortAggregateContainer:{_root.ID}", $"Catalogue:{_catalogue.ID}", _catalogue.Name, "null", "false" }
            : new[] { command, $"CohortIdentificationConfiguration:{_cic.ID}", $"Catalogue:{_catalogue.ID}", _catalogue.Name, "null", "null", "false" };

        var first = Run(Line());
        var before = Repository.GetAllObjects<AggregateConfiguration>().Length;
        var second = Run(Line());

        Assert.That(first.Completed, Is.True, $"A first name of exactly 500 characters should be accepted. RDMP said: {first.ImpossibleReason}");
        AssertRefused(second, CohortScriptRefusal.SetNameTooLong);
        Assert.Multiple(() =>
        {
            Assert.That(second.ImpossibleReason, Does.Contain("with a copy number").And.Contain("509 characters")
                .And.Contain("Give the set that has the name without a copy number another name first"));
            Assert.That(Repository.GetAllObjects<AggregateConfiguration>(), Has.Length.EqualTo(before), "A refused line should make nothing.");
        });

        // the message's remedy
        var holder = Repository.GetAllObjects<AggregateConfiguration>().Single(a => a.Name == $"cic_{_cic.ID}_People in {_catalogue.Name}");
        Run("RenameCohortSet", $"AggregateConfiguration:{holder.ID}", "Renamed first");
        var third = Run(Line());
        Assert.That(third.Completed, Is.True, $"After the first set has another name, the line should work. RDMP said: {third.ImpossibleReason}");
    }

    // The names and numbers of the reasons in package 0.1.3. Code built against a package holds the numbers, so a
    // reason is never removed or moved, and a new reason goes at the end.
    [Test]
    public void EveryReasonCodeKeepsItsNumber()
    {
        var names = (
            "MissingArgument NameMismatch ReadOnly InternalDataset ProjectNotLinked RdmpRefused ApiCatalogue " +
            "NoIdentifierColumn AmbiguousIdentifierColumn UnknownIdentifierColumn UnknownColumn DuplicateColumn " +
            "IdentifierAsExtraColumn NotInACohort DifferentCohorts JoinsItself AlreadyJoinsATable AlreadyForcedJoin " +
            "AlreadyLinked NotAParameterOwner BadParameterName DeclarationMismatch ReservedParameterName " +
            "DuplicateParameter EmptyName NameTaken BadRowCount OrderByOtherSet NoRootContainer ExtraColumnsOnSet " +
            "CommaInColumnName ColumnNameNotUsableInHandle PivotOnSet DateAxisOnSet DimensionWithoutColumn " +
            "MarkerTextInSql TooManyIdentifierColumns RepeatedSourceColumn JoinFromAPatientIndexTable NotStrictYaml " +
            "NotFormat1 UnparseableLine CreateLineNotFirst CohortNameTaken UnknownCommand WrongArgumentCount " +
            "WrongHandleCount BadHandle HandleCreatedTwice HandleUsedBeforeCreated IdInsteadOfHandle BadReference " +
            "MissingName ReferenceNotFound PropertyNotAllowed WrongArgumentKind NotALine ProjectNotLinkedInScript " +
            "ParameterNotDeclared MandatoryFiltersLeftOut TopFilterContainerExists TopXNotFixed BadExportList " +
            "FolderHoldsAnotherExport HandleUsedAfterDelete MarkerForTableNotJoined ForcedJoinWithoutJoin " +
            "ParameterDeclaredTwice LineRefused LineFailed LineHadNoEffect").Split(' ');

        Assert.Multiple(() =>
        {
            for (var i = 0; i < names.Length; i++)
                Assert.That(Enum.TryParse<CohortScriptRefusal>(names[i], out var reason) ? (int)reason : -1, Is.EqualTo(i),
                    $"The reason {names[i]} should still exist, with the number {i}.");
        });
    }

    [Test]
    public void RenameCohortSetKeepsANameTheSetItselfAlreadyHas()
    {
        var set = AddSet();
        Run("RenameCohortSet", $"AggregateConfiguration:{set.ID}", "Kept");

        var result = Run("RenameCohortSet", $"AggregateConfiguration:{set.ID}", "Kept");

        Assert.Multiple(() =>
        {
            Assert.That(Repository.GetObjectByID<AggregateConfiguration>(set.ID).Name, Is.EqualTo($"cic_{_cic.ID}_Kept"),
                "A set's own name is not taken, so it should get no copy number.");
            Assert.That(((ExecuteCommandRenameCohortSet)result.Command).NameWasTaken, Is.False);
        });
    }

    // ---- SetTopX

    [Test]
    public void SetTopXKeepsTheGivenNumberOfRowsOrderedByAColumnOfTheSet()
    {
        var set = AddSet();
        var dimension = set.AggregateDimensions.Single();

        var result = Run("SetTopX", $"AggregateConfiguration:{set.ID}", "100", $"AggregateDimension:{dimension.ID}",
            "Descending");

        var topX = set.GetTopXIfAny();
        Assert.Multiple(() =>
        {
            Assert.That(result.Completed, Is.True, $"The line should complete. RDMP said: {result.ImpossibleReason}");
            Assert.That(topX?.TopX, Is.EqualTo(100));
            Assert.That(topX?.OrderByDimensionIfAny_ID, Is.EqualTo(dimension.ID));
            Assert.That(topX?.OrderByDirection, Is.EqualTo(AggregateTopXOrderByDirection.Descending));
        });
    }

    [Test]
    public void SetTopXRefusesAColumnOfAnotherSet()
    {
        var set = AddSet();
        var otherSet = AddSet();

        var result = Run("SetTopX", $"AggregateConfiguration:{set.ID}", "100",
            $"AggregateDimension:{otherSet.AggregateDimensions.Single().ID}", "Descending");

        AssertRefused(result, CohortScriptRefusal.OrderByOtherSet);
        Assert.That(set.GetTopXIfAny(), Is.Null, "No Top X should be made.");
    }

    // ---- frozen cohorts

    [Test]
    public void EveryCommandRefusesToChangeAFrozenCohort()
    {
        var set = AddSet();
        var filter = AddFilter(set, "code = 'A'");
        var joinable = AddPatientIndexTable(_cic);
        var table = WhenIHaveA<TableInfo>();
        var project = WhenIHaveA<Project>();
        var published = new ExtractionFilter(Repository, "Published", _other) { WhereSQL = "1 = 1" };
        published.SaveToDatabase();
        var fc = (AggregateFilterContainer)set.RootFilterContainer;
        _cic.Freeze();

        var lines = new[]
        {
            new[] { "AddCatalogueToCohortSet", $"CohortAggregateContainer:{_root.ID}", $"Catalogue:{_catalogue.ID}", "null", "null", "false" },
            new[] { "AddPatientIndexTable", $"CohortIdentificationConfiguration:{_cic.ID}", $"Catalogue:{_catalogue.ID}", "null", "null", "null", "false" },
            new[] { "UsePatientIndexTable", $"AggregateConfiguration:{set.ID}", $"JoinableCohortAggregateConfiguration:{joinable.ID}", "Inner" },
            new[] { "AddForcedJoin", $"AggregateConfiguration:{set.ID}", $"TableInfo:{table.ID}", "null" },
            new[] { "LinkCohortToProject", $"CohortIdentificationConfiguration:{_cic.ID}", $"Project:{project.ID}", "null" },
            new[] { "AddCohortParameter", $"AggregateConfiguration:{set.ID}", "@window", "DECLARE @window AS int", "90", "null" },
            new[] { "AddChildFilterContainer", $"AggregateFilterContainer:{fc.ID}" },
            new[] { "SetFilterSource", $"AggregateFilter:{filter.ID}", $"ExtractionFilter:{published.ID}", "null" },
            new[] { "RenameCohortSet", $"AggregateConfiguration:{set.ID}", "New name" },
            new[] { "SetTopX", $"AggregateConfiguration:{set.ID}", "10", "null", "Ascending" },
            new[] { "AddCohortFilter", $"AggregateFilterContainer:{fc.ID}", "New filter", "1 = 1" },
            new[] { "SetText", $"AggregateConfiguration:{set.ID}", "Description", "Changed" }
        };

        var refusals = lines.Select(line => (line[0], ((CohortScriptCommand)CommandLine.RunCommand(_activator, line).Command)?.Refusal))
            .ToArray();

        Assert.That(refusals.Where(r => r.Item2 != CohortScriptRefusal.ReadOnly).Select(r => r.Item1), Is.Empty,
            "Every plugin command should refuse to change a frozen cohort.");
    }

    // ---- helpers

    private (bool Completed, string ImpossibleReason, IAtomicCommand Command) Run(params string[] line) =>
        CommandLine.RunCommand(_activator, line);

    private static void AssertRefused((bool Completed, string ImpossibleReason, IAtomicCommand Command) result,
        CohortScriptRefusal expected)
    {
        Assert.That(result.Completed, Is.False, "The line should not run.");
        var command = result.Command as CohortScriptCommand;
        Assert.That(command?.Refusal, Is.EqualTo(expected), $"The refusal should be {expected}. RDMP said: {result.ImpossibleReason}");
    }

    private void MarkOtherColumnAsIdentifier()
    {
        _other.IsExtractionIdentifier = true;
        _other.SaveToDatabase();
    }

    private void MakeMandatoryFilter()
    {
        new ExtractionFilter(Repository, "Adults only", _other) { WhereSQL = "age >= 18", IsMandatory = true }
            .SaveToDatabase();
    }

    private JoinableCohortAggregateConfiguration AddPatientIndexTable(CohortIdentificationConfiguration cic)
    {
        var result = Run("AddPatientIndexTable", $"CohortIdentificationConfiguration:{cic.ID}", $"Catalogue:{_catalogue.ID}",
            _catalogue.Name, "null", "null", "false");
        Assert.That(result.Completed, Is.True, $"Setting up a patient index table should work. RDMP said: {result.ImpossibleReason}");
        return ((ExecuteCommandAddPatientIndexTable)result.Command).CreatedJoinable;
    }

    private AggregateConfiguration AddSet()
    {
        var set = new AggregateConfiguration(Repository, _catalogue, "Commands set");
        _ = new AggregateDimension(Repository, _identifier, set);
        _cic.EnsureNamingConvention(set);
        _root.AddChild(set, 0);
        var fc = new AggregateFilterContainer(Repository, FilterContainerOperation.AND);
        set.RootFilterContainer_ID = fc.ID;
        set.SaveToDatabase();
        return set;
    }

    private AggregateFilter AddFilter(AggregateConfiguration set, string whereSql)
    {
        var filter = new AggregateFilter(Repository, "A filter", (AggregateFilterContainer)set.RootFilterContainer)
        {
            WhereSQL = whereSql
        };
        filter.SaveToDatabase();
        return filter;
    }

    private Catalogue MakeCatalogue(string name, out ExtractionInformation idEi, out ExtractionInformation otherEi)
    {
        var throwaway = WhenIHaveA(Repository, out otherEi, out var firstEi);
        var cata = throwaway.Catalogue;
        cata.Name = name;
        cata.SaveToDatabase();
        firstEi.IsExtractionIdentifier = true;
        firstEi.SaveToDatabase();
        idEi = firstEi;
        throwaway.DeleteInDatabase();
        return cata;
    }
}
