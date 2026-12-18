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
using Rdmp.Core.CommandLine.Interactive;
using Rdmp.Core.Curation.Data;
using Rdmp.Core.Curation.Data.Cohort;
using Rdmp.Core.DataExport.Data;
using Rdmp.Core.Repositories;
using Rdmp.Core.ReusableLibraryCode.Checks;
using RdmpCohortScript;
using Tests.Common;

namespace HICPluginTests;

/// <summary>
/// The rebuild of a format 1 script: the checks it runs before building anything, and how it stops at a line that
/// fails. Each check has a script that breaks only that rule.
/// </summary>
internal class CohortScriptRebuildTests : UnitTests
{
    private Catalogue _catalogue;
    private ExtractionInformation _identifier;
    private string _column;

    [SetUp]
    public void MakeCatalogue()
    {
        var throwaway = WhenIHaveA(Repository, out _, out var first);
        _catalogue = throwaway.Catalogue;
        _catalogue.Name = $"Rebuild catalogue {Guid.NewGuid():N}";
        _catalogue.SaveToDatabase();
        first.IsExtractionIdentifier = true;
        first.SaveToDatabase();
        _identifier = first;
        _column = first.GetRuntimeName();
        throwaway.DeleteInDatabase();
    }

    private string CreateLine => "CreateNewCohortIdentificationConfiguration \"Rebuild test\" => $cic1 $c1 $c2 $c3";

    private string SetLine(string catalogueName = null, string id = null) =>
        $"AddCatalogueToCohortSet CohortAggregateContainer:$c2 Catalogue:{id ?? _catalogue.ID.ToString()} {catalogueName ?? $"\"{_catalogue.Name}\""} \"{_column}\" false => $a1 $a1.{_column}";

    // ---- a script that is right

    [Test]
    public void AGoodScriptBuildsTheCohortAndBindsEachHandleToWhatItsLineMade()
    {
        var name = $"Built {Guid.NewGuid():N}";
        Rebuild(Script(CreateLine, SetLine(), "SetText CohortAggregateContainer:$c2 Name \"Inclusion\"", "Delete CohortAggregateContainer:$c3"), name);

        var cic = Repository.GetAllObjectsWhere<CohortIdentificationConfiguration>("Name", name).Single();
        var children = cic.RootCohortAggregateContainer.GetSubContainers();
        Assert.Multiple(() =>
        {
            Assert.That(children.Select(c => c.Name), Is.EqualTo(new[] { "Inclusion" }),
                "The first automatic container should be renamed and the second deleted.");
            Assert.That(children.Single().GetAggregateConfigurations().Single().Catalogue.ID, Is.EqualTo(_catalogue.ID),
                "The set should be in the container its line named.");
        });
    }

    // ---- the file

    [Test]
    public void AScriptFromAnEarlierExportIsRefusedWithAnExplanation()
    {
        var problems = Check("Commands:\n  - CreateNewCohortIdentificationConfiguration \"Old\" => $c1\n");

        Assert.That(problems.Select(p => p.Reason), Has.Member(CohortScriptRefusal.NotFormat1));
        Assert.That(problems.Single(p => p.Reason == CohortScriptRefusal.NotFormat1).Message, Does.Contain("earlier version of the export"));
    }

    [Test]
    public void AValueThatIsNotDoubleQuotedIsRefused()
    {
        var problems = Check($"cohort-script-format: \"1\"\nCommands:\n  - {CreateLine}\n");

        Assert.That(problems.Select(p => p.Reason), Has.Member(CohortScriptRefusal.NotStrictYaml));
    }

    // ---- one test per check

    [TestCase("Frobnicate CohortAggregateContainer:$c1", CohortScriptRefusal.UnknownCommand, TestName = "AnUnknownCommandIsRefused")]
    [TestCase("Set CohortAggregateContainer:$c1 Operation", CohortScriptRefusal.WrongArgumentCount, TestName = "AWrongNumberOfArgumentsIsRefused")]
    [TestCase("AddCohortSubContainer CohortAggregateContainer:$c1", CohortScriptRefusal.WrongHandleCount, TestName = "AMissingHandleIsRefused")]
    [TestCase("AddCohortSubContainer CohortAggregateContainer:$c1 => $a9", CohortScriptRefusal.BadHandle, TestName = "AHandleOfTheWrongRoleIsRefused")]
    [TestCase("AddCohortSubContainer CohortAggregateContainer:$c1 => $c2", CohortScriptRefusal.HandleCreatedTwice, TestName = "AHandleCreatedTwiceIsRefused")]
    [TestCase("Set AggregateConfiguration:$a9 Order \"0\"", CohortScriptRefusal.HandleUsedBeforeCreated, TestName = "AHandleUsedBeforeItIsCreatedIsRefused")]
    [TestCase("Set CohortAggregateContainer:12 Operation UNION", CohortScriptRefusal.IdInsteadOfHandle, TestName = "SetOnAnExistingObjectByIdIsRefused")]
    [TestCase("Delete CohortAggregateContainer:12", CohortScriptRefusal.IdInsteadOfHandle, TestName = "DeleteOfAnExistingObjectByIdIsRefused")]
    [TestCase("Set CohortAggregateContainer:$c1 ID \"7\"", CohortScriptRefusal.PropertyNotAllowed, TestName = "SetOnAPropertyTheFormatDoesNotAllowIsRefused")]
    [TestCase("CreateNewCohortIdentificationConfiguration \"Second\" => $cic2 $c4 $c5 $c6", CohortScriptRefusal.CreateLineNotFirst, TestName = "ASecondCreateLineIsRefused")]
    [TestCase("AddCohortFilter AggregateFilterContainer:$fc1 \"F\" \"x = ix{$j9}.y\" => $f1", CohortScriptRefusal.HandleUsedBeforeCreated, TestName = "AMarkerForAPatientIndexTableNotYetMadeIsRefused")]
    public void ALineThatBreaksARuleIsRefused(string line, CohortScriptRefusal expected)
    {
        var problems = Check(Script(CreateLine, line));

        Assert.That(problems.Select(p => p.Reason), Has.Member(expected), string.Join(Environment.NewLine, problems));
    }

    [Test]
    public void AReferenceWithoutANameIsRefused()
    {
        Assert.That(Check(Script(CreateLine, SetLine("null"))).Select(p => p.Reason), Has.Member(CohortScriptRefusal.MissingName));
    }

    [Test]
    public void AReferenceToAnObjectThatDoesNotExistIsRefused()
    {
        Assert.That(Check(Script(CreateLine, SetLine(id: "987654"))).Select(p => p.Reason), Has.Member(CohortScriptRefusal.ReferenceNotFound));
    }

    [Test]
    public void AReferenceWhoseNameDiffersIsRefused()
    {
        Assert.That(Check(Script(CreateLine, SetLine("\"Another name\""))).Select(p => p.Reason), Has.Member(CohortScriptRefusal.NameMismatch));
    }

    [Test]
    public void ACohortNameAlreadyTakenIsRefused()
    {
        var taken = new CohortIdentificationConfiguration(Repository, $"Taken {Guid.NewGuid():N}");

        Assert.That(Check(Script(CreateLine), taken.Name).Select(p => p.Reason), Has.Member(CohortScriptRefusal.CohortNameTaken));
    }

    [Test]
    public void EveryProblemIsListedWithItsLineInTheFile()
    {
        // the header takes lines 1 and 2, so command n is on file line n + 2
        var problems = Check(Script(CreateLine, "Frobnicate x", SetLine("\"Another name\"")));

        Assert.That(problems.Select(p => (p.FileLine, p.Reason)), Is.SupersetOf(new[]
        {
            (4, CohortScriptRefusal.UnknownCommand), (5, CohortScriptRefusal.NameMismatch)
        }));
    }

    [Test]
    public void NothingIsBuiltWhenTheCheckFindsAProblem()
    {
        var name = $"Not built {Guid.NewGuid():N}";

        Assert.That(() => Rebuild(Script(CreateLine, "Frobnicate x"), name), Throws.TypeOf<CohortScriptProblemsException>());
        Assert.That(Repository.GetAllObjectsWhere<CohortIdentificationConfiguration>("Name", name), Is.Empty);
    }

    // ---- a line that fails while the rebuild runs

    [Test]
    public void ALineRdmpRefusesStopsTheRebuildAndNamesTheLine()
    {
        var project = WhenIHaveA<Project>();
        var link = $"LinkCohortToProject CohortIdentificationConfiguration:$cic1 Project:{project.ID} \"{project.Name}\"";
        var name = $"Stops {Guid.NewGuid():N}";

        var e = Assert.Throws<CohortScriptRebuildException>(() => Rebuild(Script(CreateLine, link, link), name));

        Assert.Multiple(() =>
        {
            Assert.That(e.Reason, Is.EqualTo(CohortScriptRefusal.LineRefused), "RDMP refuses the second link to the same project.");
            Assert.That(e.CommandRefusal, Is.EqualTo(CohortScriptRefusal.AlreadyLinked), "The command's own reason should be kept.");
            Assert.That(e.FileLine, Is.EqualTo(5), "The message should name the second link line.");
            Assert.That(e.Message, Does.Contain("Line 5").And.Contain("was removed"),
                "The message should name the line and say that the partly built cohort was removed.");
            Assert.That(Repository.GetAllObjectsWhere<CohortIdentificationConfiguration>("Name", name), Is.Empty,
                "The partly built cohort should be gone.");
        });
    }

    // ---- quoting, null text, markers outside SQL, malformed entries

    [Test]
    public void AQuotedTargetCannotReachAnExistingObject()
    {
        var existing = new CohortAggregateContainer(Repository, SetOperation.UNION) { Name = "Someone else's" };
        existing.SaveToDatabase();
        var name = $"Quoted {Guid.NewGuid():N}";
        var script = Script(CreateLine, $"SetText \"CohortAggregateContainer:{existing.ID}\" Name \"Changed\"");

        Assert.That(Check(script).Select(p => p.Reason), Has.Member(CohortScriptRefusal.WrongArgumentKind));
        Assert.That(() => Rebuild(script, name), Throws.TypeOf<CohortScriptProblemsException>());
        Assert.That(Repository.GetObjectByID<CohortAggregateContainer>(existing.ID).Name, Is.EqualTo("Someone else's"),
            "The existing container should not change.");
    }

    [TestCase(false, TestName = "SetOnSharedMetadataIsRefused(bare)")]
    [TestCase(true, TestName = "SetOnSharedMetadataIsRefused(quoted)")]
    public void SetOnSharedMetadataIsRefused(bool quoted)
    {
        var target = quoted ? $"\"Catalogue:{_catalogue.ID}\"" : $"Catalogue:{_catalogue.ID}";
        var script = Script(CreateLine, $"Set {target} Name \"Changed\"");

        Assert.That(() => Rebuild(script, $"Shared {Guid.NewGuid():N}"), Throws.TypeOf<CohortScriptProblemsException>()
            .With.Property(nameof(CohortScriptProblemsException.Problems)).Some
            .With.Property(nameof(CohortScriptProblem.Reason)).EqualTo(CohortScriptRefusal.WrongArgumentKind));
        Assert.That(Repository.GetObjectByID<Catalogue>(_catalogue.ID).Name, Does.StartWith("Rebuild catalogue"),
            "The catalogue should not change.");
    }

    [Test]
    public void TheWordNullAsTextAndNullAsAnSqlValueSurviveARoundTrip()
    {
        var original = new CohortIdentificationConfiguration(Repository, $"Null text {Guid.NewGuid():N}") { Description = "null" };
        original.SaveToDatabase();
        original.CreateRootContainerIfNotExists();
        new AnyTableSqlParameter(Repository, original, "DECLARE @x AS varchar(10)") { Value = "NULL" }.SaveToDatabase();

        var rebuilt = RoundTrip(original);

        Assert.Multiple(() =>
        {
            Assert.That(rebuilt.Description, Is.EqualTo("null"), "A description that is the word null should stay that text.");
            Assert.That(rebuilt.GetAllParameters().Single().Value, Is.EqualTo("NULL"),
                "An SQL value NULL should stay NULL, not become no value.");
        });
    }

    [Test]
    public void ACohortClonedInRdmpIsExportedAndRebuiltWithItsSetNames()
    {
        var first = new CohortIdentificationConfiguration(Repository, $"First {Guid.NewGuid():N}");
        first.CreateRootContainerIfNotExists();
        var set = new Rdmp.Core.Curation.Data.Aggregation.AggregateConfiguration(Repository, _catalogue, "Seen in the last year") { CountSQL = null };
        set.SaveToDatabase();
        _ = new Rdmp.Core.Curation.Data.Aggregation.AggregateDimension(Repository, _identifier, set);
        first.EnsureNamingConvention(set);
        first.RootCohortAggregateContainer.AddChild(set, 0);

        var clone = first.CreateClone(ThrowImmediatelyCheckNotifier.Quiet, Repository);
        var cloned = clone.RootCohortAggregateContainer.GetAggregateConfigurations().Single();
        Assert.That(cloned.Name, Is.EqualTo($"cic_{clone.ID}_cic_{first.ID}_Seen in the last year"),
            "RDMP's clone should put the new prefix in front of the old one. If RDMP changes this, the test needs another fixture.");

        var rebuilt = RoundTrip(clone);

        Assert.Multiple(() =>
        {
            Assert.That(rebuilt.RootCohortAggregateContainer.GetAggregateConfigurations().Single().Name,
                Is.EqualTo($"cic_{rebuilt.ID}_cic_{first.ID}_Seen in the last year"),
                "The rebuilt set should keep the name after the cohort's own prefix.");
            Assert.That(RenamesIn(rebuilt), Is.EqualTo(RenamesIn(clone)).And.EqualTo(new[] { $"cic_{first.ID}_Seen in the last year" }),
                "A second export should write the same name.");
        });
    }

    // RDMP adds "(Copy 1)" to a taken name only when the typed name has no prefix. A person who renames a set and
    // keeps the prefix can give two sets one name.
    [Test]
    public void ACohortWithTwoSetsOfOneNameIsExportedWithACopyNameAndRebuiltWithIt()
    {
        var original = CohortWithSetsNamed("Diabetes", "Diabetes", "Diabetes (Copy 1)");
        var prefix = $"cic_{original.ID}_";

        Assert.That(original.RootCohortAggregateContainer.GetAggregateConfigurations().Select(s => s.Name),
            Is.EquivalentTo(new[] { prefix + "Diabetes", prefix + "Diabetes", prefix + "Diabetes (Copy 1)" }),
            "The fixture should have two sets with one name.");

        var writer = new BuildScriptWriter(original, RepositoryLocator);
        var document = writer.Document();
        var rebuilt = RoundTrip(original);

        Assert.Multiple(() =>
        {
            Assert.That(RenamesIn(original), Is.EqualTo(new[] { "Diabetes", "Diabetes (Copy 2)", "Diabetes (Copy 1)" }),
                "The second set should be written with the first copy number that no set of the cohort has.");
            Assert.That(writer.Notes(), Has.Count.EqualTo(1), "The export should tell about the one set it gives another name.");
            Assert.That(writer.Notes().Single(), Does.Contain("\"Diabetes (Copy 2)\"").And.Contain("another set called \"Diabetes\""));
            Assert.That(document, Does.Contain("# the cohort has another set called \"Diabetes\""),
                "The script should say beside the line why the name differs from the cohort's.");
            Assert.That(Warnings(document), Is.Empty, "An exported script gives each set its own name, so the check has nothing to warn about.");
            Assert.That(rebuilt.RootCohortAggregateContainer.GetAggregateConfigurations().Select(s => s.Name),
                Is.EquivalentTo(new[] { "Diabetes", "Diabetes (Copy 2)", "Diabetes (Copy 1)" }.Select(n => $"cic_{rebuilt.ID}_{n}")),
                "The rebuilt sets should have the names of the script.");
            Assert.That(RenamesIn(rebuilt), Is.EqualTo(RenamesIn(original)), "A second export should write the same names.");
            Assert.That(new BuildScriptWriter(rebuilt, RepositoryLocator).Notes(), Is.Empty,
                "The rebuilt cohort has no shared name, so its export changes none.");
        });
    }

    // YAML ends a line at these characters too, and the comment beside the line must stay on one line
    [TestCase('\u2028', TestName = "ASharedSetNameWithALineSeparatorIsExportedAndRebuilt")]
    [TestCase('\u2029', TestName = "ASharedSetNameWithAParagraphSeparatorIsExportedAndRebuilt")]
    [TestCase('\u0085', TestName = "ASharedSetNameWithANextLineCharacterIsExportedAndRebuilt")]
    [TestCase('\0', TestName = "ASharedSetNameWithANulCharacterIsExportedAndRebuilt")]
    public void ASharedSetNameWithACharacterYamlCannotHoldInACommentIsExportedAndRebuilt(char character)
    {
        var name = $"Visit{character}notes";
        var original = CohortWithSetsNamed(name, name);

        var document = new BuildScriptWriter(original, RepositoryLocator).Document();
        var problems = new List<CohortScriptProblem>();
        CohortScriptReader.Read(document, problems);
        var rebuilt = RoundTrip(original);

        Assert.Multiple(() =>
        {
            Assert.That(problems, Is.Empty, $"The exported script should be read without a problem. Script:{Environment.NewLine}{document}");
            Assert.That(document, Does.Contain("# the cohort has another set called \"Visit\\"),
                "The comment should give the first name with the character written as an escape.");
            Assert.That(rebuilt.RootCohortAggregateContainer.GetAggregateConfigurations().Select(s => s.Name),
                Is.EquivalentTo(new[] { $"cic_{rebuilt.ID}_{name}", $"cic_{rebuilt.ID}_{name} (Copy 1)" }),
                "The rebuilt sets should have the name whole, once with a copy number.");
        });
    }

    // RDMP stores a set's name in a column of 500 characters, and its cic_<id>_ prefix counts
    [Test]
    public void TheExportRefusesASharedSetNameThatIsTooLongForACopyNumberAndWorksAfterARename()
    {
        // the name alone just fits in a new cohort, so only the copy number is too much
        var original = CohortWithSetsNamed("Placeholder one", "Placeholder two");
        var longName = $"cic_{original.ID}_{new string('n', 500 - NewPrefix().Length)}";
        var sets = original.RootCohortAggregateContainer.GetAggregateConfigurations();
        foreach (var set in sets)
        {
            set.Name = longName;
            set.SaveToDatabase();
        }

        var refused = Assert.Throws<CohortScriptExportException>(() => new BuildScriptWriter(original, RepositoryLocator).Document());
        sets[1].Name = $"cic_{original.ID}_Another name";
        sets[1].SaveToDatabase();

        Assert.Multiple(() =>
        {
            Assert.That(refused.Reason, Is.EqualTo(CohortScriptRefusal.SetNameTooLong));
            Assert.That(refused.Message, Does.Contain("at least 509 characters").And.Contain("Give one of the two sets another name"));
            Assert.That(() => new BuildScriptWriter(original, RepositoryLocator).Document(), Throws.Nothing,
                "The message's remedy, another name for one of the two sets, should let the export work.");
        });
    }

    // A new cohort's id can have more digits than the exported cohort's, and then its prefix is longer. The export
    // measures with the prefix of a new cohort, as the check does, so it never writes a script the check refuses.
    [Test]
    public void TheExportRefusesACopyNameThatFitsTheCohortsOwnPrefixButNotANewCohorts()
    {
        // start with a cohort whose id has as many digits as the next id
        var original = CohortWithSetsNamed("Placeholder one", "Placeholder two");
        while ($"{original.ID + 1}".Length != $"{original.ID}".Length)
            original = CohortWithSetsNamed("Placeholder one", "Placeholder two");
        var ownPrefix = $"cic_{original.ID}_";
        var name = new string('n', 500 - ownPrefix.Length - " (Copy 1)".Length);
        foreach (var set in original.RootCohortAggregateContainer.GetAggregateConfigurations())
        {
            set.Name = ownPrefix + name;
            set.SaveToDatabase();
        }

        var activator = new ConsoleInputManager(RepositoryLocator, ThrowImmediatelyCheckNotifier.Quiet) { DisallowInput = true };
        var outDir = new DirectoryInfo(Path.Join(Path.GetTempPath(), $"rdmp-cohortscript-{Guid.NewGuid()}"));
        try
        {
            // while a new cohort's prefix is as long as this cohort's, the copy name has exactly 500 characters
            Assert.That(NewPrefix().Length, Is.EqualTo(ownPrefix.Length), "The fixture should start with prefixes of one length.");
            new ExecuteCommandExportCohortAsScript(activator, original, outDir).Execute();
            var script = new FileInfo(Path.Join(outDir.FullName, original.Name, "build.script.yaml"));
            var firstExport = File.ReadAllText(script.FullName);
            var checkedWhileItFits = Check(firstExport);

            // more cohorts, until a new cohort's id has one more digit
            while (NewPrefix().Length == ownPrefix.Length)
                _ = new CohortIdentificationConfiguration(Repository, $"Filler {Guid.NewGuid():N}");

            var refused = Assert.Throws<CohortScriptExportException>(() => new ExecuteCommandExportCohortAsScript(activator, original, outDir).Execute());

            Assert.Multiple(() =>
            {
                Assert.That(checkedWhileItFits, Is.Empty, "The export that fits should pass the check.");
                Assert.That(refused.Reason, Is.EqualTo(CohortScriptRefusal.SetNameTooLong));
                Assert.That(refused.Message, Does.Contain("at least 501 characters"));
                Assert.That(File.ReadAllText(script.FullName), Is.EqualTo(firstExport), "A refused export should leave the earlier export as it was.");
                Assert.That(Check(firstExport).Select(p => p.Reason), Is.EqualTo(new[] { CohortScriptRefusal.SetNameTooLong }),
                    "The check should refuse the earlier script now, for the same reason as the export.");
            });
        }
        finally
        {
            if (outDir.Exists) outDir.Delete(true);
        }
    }

    [Test]
    public void TheExportRefusesASetNameThatIsTooLongForANewCohortAndWorksWithAShorterOne()
    {
        var original = CohortWithSetsNamed("Placeholder");
        var set = original.RootCohortAggregateContainer.GetAggregateConfigurations().Single();
        var fits = new string('n', 500 - NewPrefix().Length);
        set.Name = $"cic_{original.ID}_{fits}n";
        set.SaveToDatabase();

        var refused = Assert.Throws<CohortScriptExportException>(() => new BuildScriptWriter(original, RepositoryLocator).Document());
        set.Name = $"cic_{original.ID}_{fits}";
        set.SaveToDatabase();
        var document = new BuildScriptWriter(original, RepositoryLocator).Document();

        Assert.Multiple(() =>
        {
            Assert.That(refused.Reason, Is.EqualTo(CohortScriptRefusal.SetNameTooLong));
            Assert.That(refused.Message, Does.Contain("at least 501 characters").And.Contain("at least 1 character(s) shorter"));
            Assert.That(Check(document), Is.Empty, "The message's remedy, a name one character shorter, should give a script that passes the check.");
        });
    }

    // RDMP saves a new set as "People in <catalogue>", with a copy number when that name is taken, before the
    // script's next line runs. A later rename cannot help.
    [Test]
    public void TheCheckRefusesASetLineWhoseFirstNameRdmpCannotStoreAndPassesOnceTheOtherSetIsRenamedFirst()
    {
        // "People in <catalogue>" fits in a new cohort, with one character to spare in case the built cohort's id
        // has one more digit. With a copy number it does not fit.
        _ = new CohortIdentificationConfiguration(Repository, $"Existing {Guid.NewGuid():N}");
        _catalogue.Name = new string('c', 500 - NewPrefix().Length - "People in ".Length - 1);
        _catalogue.SaveToDatabase();
        var second = SetLine().Replace("$a1", "$a2");
        var rename = "RenameCohortSet AggregateConfiguration:$a2 \"Short\"";

        var problems = Check(Script(CreateLine, SetLine(), second, rename));
        var remedy = Script(CreateLine, SetLine(), "RenameCohortSet AggregateConfiguration:$a1 \"First\"", second, rename);
        var name = $"First names {Guid.NewGuid():N}";

        Assert.Multiple(() =>
        {
            // the header takes lines 1 and 2, so command 3, the second set line, is on file line 5
            Assert.That(problems.Select(p => (p.Reason, p.FileLine)), Is.EqualTo(new[] { (CohortScriptRefusal.SetNameTooLong, 5) }),
                "The check should refuse the set line, not the rename after it.");
            Assert.That(problems.Single().Message, Does.Contain("with a copy number").And.Contain("at least 508 characters")
                .And.Contain("Give set $a1 another name before this line"));
            Assert.That(Check(remedy), Is.Empty, "The message's remedy, a rename of the first set before the second set line, should pass the check.");
            Assert.That(() => Rebuild(remedy, name), Throws.Nothing, "The script with the remedy should build.");
        });
    }

    [Test]
    public void TheCheckRefusesASetLineForACatalogueWhoseNameIsTooLongAndPassesWithAShorterName()
    {
        var fits = new string('c', 500 - NewPrefix().Length - "People in ".Length);
        _catalogue.Name = fits + "c";
        _catalogue.SaveToDatabase();
        var problems = Check(Script(CreateLine, SetLine()));

        _catalogue.Name = fits;
        _catalogue.SaveToDatabase();

        Assert.Multiple(() =>
        {
            Assert.That(problems.Select(p => (p.Reason, p.FileLine)), Is.EqualTo(new[] { (CohortScriptRefusal.SetNameTooLong, 4) }));
            Assert.That(problems.Single().Message, Does.Contain("at least 501 characters").And.Contain("at least 1 character(s) shorter"));
            Assert.That(Check(Script(CreateLine, SetLine())), Is.Empty, "The message's remedy, a catalogue name one character shorter, should pass the check.");
        });
    }

    [Test]
    public void TheExportRefusesASetWhoseFirstNameRdmpCouldNotStoreAndWorksWithAShorterCatalogueName()
    {
        // one set keeps "People in <catalogue>", so a second set of the catalogue starts with a copy number
        var original = CohortWithSetsNamed("Placeholder", "Short");
        var kept = original.RootCohortAggregateContainer.GetAggregateConfigurations().Single(s => s.Name.EndsWith("Placeholder"));
        var fits = new string('c', 500 - NewPrefix().Length - "People in ".Length - " (Copy 1)".Length);
        void NameTheCatalogue(string name)
        {
            _catalogue.Name = name;
            _catalogue.SaveToDatabase();
            kept.Name = $"cic_{original.ID}_People in {name}";
            kept.SaveToDatabase();
        }

        NameTheCatalogue(fits + "c");
        var refused = Assert.Throws<CohortScriptExportException>(() => new BuildScriptWriter(original, RepositoryLocator).Document());
        NameTheCatalogue(fits);
        var document = new BuildScriptWriter(original, RepositoryLocator).Document();

        Assert.Multiple(() =>
        {
            Assert.That(refused.Reason, Is.EqualTo(CohortScriptRefusal.SetNameTooLong));
            Assert.That(refused.Message, Does.Contain("with a copy number").And.Contain("at least 501 characters").And.Contain("at least 1 character(s) shorter"));
            Assert.That(Check(document), Is.Empty, "The message's remedy, a catalogue name one character shorter, should give a script that passes the check.");
        });
    }

    [Test]
    public void TheCheckRefusesASetNameThatCannotFitRdmpsLimitWithTheShortestPrefixTheCohortCanGet()
    {
        // the new cohort's id is higher than every cohort's on the platform
        var existing = new CohortIdentificationConfiguration(Repository, $"Existing {Guid.NewGuid():N}");
        var fits = new string('n', 500 - $"cic_{existing.ID + 1}_".Length);
        string Renamed(string name) => Script(CreateLine, SetLine(), $"RenameCohortSet AggregateConfiguration:$a1 \"{name}\"");

        var tooLong = Check(Renamed(fits + "n"));

        Assert.Multiple(() =>
        {
            Assert.That(tooLong.Select(p => (p.Reason, p.FileLine)), Is.EqualTo(new[] { (CohortScriptRefusal.SetNameTooLong, 5) }),
                "A name one character over the limit should be refused before anything is built, with its line.");
            Assert.That(tooLong.Single().Message, Does.Contain("at least 501 characters").And.Contain("at least 1 character(s) shorter"));
            Assert.That(Check(Renamed(fits)), Is.Empty, "The message's remedy, a name one character shorter, should pass the check.");
        });
    }

    [Test]
    public void AScriptThatGivesTwoSetsOneNameBuildsWithACopyNameAndTheCheckSaysSo()
    {
        string TwoSets(string secondName) => Script(CreateLine,
            SetLine(), "RenameCohortSet AggregateConfiguration:$a1 \"Diabetes\"",
            SetLine().Replace("$a1", "$a2"), $"RenameCohortSet AggregateConfiguration:$a2 \"{secondName}\"");

        var script = TwoSets("Diabetes");
        var warnings = Warnings(script);
        var name = $"Two names {Guid.NewGuid():N}";
        Rebuild(script, name);
        var built = Repository.GetAllObjectsWhere<CohortIdentificationConfiguration>("Name", name).Single();

        Assert.Multiple(() =>
        {
            Assert.That(Check(script), Is.Empty, "A repeated set name should not stop a build.");
            Assert.That(warnings.Select(w => w.Reason), Is.EqualTo(new[] { CohortScriptRefusal.SetNameRepeated }));
            // the header takes lines 1 and 2, so command 5 is on file line 7 and command 3 on file line 5
            Assert.That(warnings.Single().FileLine, Is.EqualTo(7), "The warning should point at the second rename line.");
            Assert.That(warnings.Single().Message, Does.Contain("set $a1 already has (line 5)").And.Contain("\"Diabetes (Copy 1)\""),
                "The warning should name the set that has the name and the name the build gives.");
            Assert.That(built.RootCohortAggregateContainer.GetAllAggregateConfigurationsRecursively().Select(s => s.Name),
                Is.EquivalentTo(new[] { $"cic_{built.ID}_Diabetes", $"cic_{built.ID}_Diabetes (Copy 1)" }),
                "The build should give the second set the name the warning promised.");
            Assert.That(Warnings(TwoSets("Diabetes, type 2")), Is.Empty,
                "The warning's remedy, another name on the line, should remove the warning.");
        });
    }

    // RDMP calls a new set "People in <catalogue>", and the second set of one catalogue "People in <catalogue> (Copy 1)"
    [Test]
    public void TheCheckWarnsWhenALineAsksForTheNameAnotherSetGotFromItsCatalogue()
    {
        var script = Script(CreateLine, SetLine(), SetLine().Replace("$a1", "$a2"),
            $"RenameCohortSet AggregateConfiguration:$a2 {ScriptLine.QuoteText($"People in {_catalogue.Name}")}");

        var warnings = Warnings(script);
        var name = $"Default names {Guid.NewGuid():N}";
        Rebuild(script, name);
        var built = Repository.GetAllObjectsWhere<CohortIdentificationConfiguration>("Name", name).Single();

        Assert.Multiple(() =>
        {
            Assert.That(warnings.Select(w => w.Reason), Is.EqualTo(new[] { CohortScriptRefusal.SetNameRepeated }));
            Assert.That(warnings.Single().Message, Does.Contain($"\"People in {_catalogue.Name} (Copy 1)\""));
            Assert.That(built.RootCohortAggregateContainer.GetAllAggregateConfigurationsRecursively().Select(s => s.Name),
                Is.EquivalentTo(new[] { $"cic_{built.ID}_People in {_catalogue.Name}", $"cic_{built.ID}_People in {_catalogue.Name} (Copy 1)" }),
                "The build should give the names the check worked out.");
        });
    }

    // A set that the build did not make can have a name that starts with the new cohort's prefix, cic_<id>_. The
    // clean-up after a failed build removes what the build made, and must leave that set alone.
    [TestCase("AddCatalogueToCohortSet", TestName = "AFailedSetLineLeavesAnOlderSetThatOnlySharesTheNewCohortsPrefix")]
    [TestCase("AddPatientIndexTable", TestName = "AFailedPatientIndexTableLineLeavesAnOlderSetThatOnlySharesTheNewCohortsPrefix")]
    [TestCase("SetTopX", TestName = "AFailedLaterLineLeavesAnOlderSetThatOnlySharesTheNewCohortsPrefix")]
    public void AFailedBuildLeavesAnOlderSetThatOnlySharesTheNewCohortsPrefix(string failingLine)
    {
        var older = new Rdmp.Core.Curation.Data.Aggregation.AggregateConfiguration(Repository, _catalogue, "Placeholder") { CountSQL = null };
        older.SaveToDatabase();
        var column = new Rdmp.Core.Curation.Data.Aggregation.AggregateDimension(Repository, _identifier, older);

        // the memory repository numbers every object from one counter, so the build's cohort gets the next number
        var cohortId = column.ID + 1;
        var failsOnItsFirstName = failingLine != "SetTopX";
        if (failsOnItsFirstName)
        {
            // "People in <catalogue>" fits, but the older set has that name, and the copy number does not fit
            _catalogue.Name = new string('c', 500 - $"cic_{cohortId}_People in  (Copy 1)".Length + 1);
            _catalogue.SaveToDatabase();
        }

        older.Name = failsOnItsFirstName ? $"cic_{cohortId}_People in {_catalogue.Name}" : $"cic_{cohortId}_Independent";
        older.SaveToDatabase();
        var before = Counts();

        var script = failingLine switch
        {
            "AddCatalogueToCohortSet" => Script(CreateLine, SetLine()),
            "AddPatientIndexTable" => Script(CreateLine,
                $"AddPatientIndexTable CohortIdentificationConfiguration:$cic1 Catalogue:{_catalogue.ID} \"{_catalogue.Name}\" \"{_column}\" null false => $a1 $j1 $a1.{_column}"),
            _ => Script(CreateLine, SetLine(), "SetTopX AggregateConfiguration:$a1 0 null Descending")
        };
        var failure = Assert.Throws<CohortScriptRebuildException>(() => Rebuild(script, $"Fails {Guid.NewGuid():N}"));

        Assert.Multiple(() =>
        {
            Assert.That(failure.Cleanup?.Cohort?.ID, Is.EqualTo(cohortId),
                "The fixture should give the older set the prefix of the cohort the build made.");
            Assert.That(failure.CommandRefusal, Is.EqualTo(failsOnItsFirstName ? CohortScriptRefusal.SetNameTooLong : CohortScriptRefusal.BadRowCount));
            Assert.That(older.Exists(), Is.True, "The older set should still be there.");
            Assert.That(column.Exists(), Is.True, "The older set's column should still be there.");
            Assert.That(Repository.GetAllObjects<Rdmp.Core.Curation.Data.Aggregation.AggregateDimension>().Where(d => d.AggregateConfiguration_ID == older.ID).Select(d => d.ID),
                Is.EqualTo(new[] { column.ID }), "The column should still belong to the older set.");
            Assert.That(Counts(), Is.EqualTo(before), "Nothing of the failed build should be left, and nothing else should be gone.");
            Assert.That(failure.Cleanup?.Incomplete, Is.False);
        });
    }

    // RDMP saves a new set before it puts the set in a container, so a line can fail in between. The clean-up knows
    // such a set from the run's own record, not from its name.
    [Test]
    public void TheCleanUpRemovesASetTheRunSavedOutsideTheTreeAndLeavesAnotherSetWithTheSamePrefix()
    {
        var cohort = new CohortIdentificationConfiguration(Repository, $"Partly built {Guid.NewGuid():N}");
        cohort.CreateRootContainerIfNotExists();
        Rdmp.Core.Curation.Data.Aggregation.AggregateConfiguration Loose(string name)
        {
            var set = new Rdmp.Core.Curation.Data.Aggregation.AggregateConfiguration(Repository, _catalogue, $"cic_{cohort.ID}_{name}") { CountSQL = null };
            set.SaveToDatabase();
            return set;
        }

        var saved = Loose("Saved by the run");
        var savedColumn = new Rdmp.Core.Curation.Data.Aggregation.AggregateDimension(Repository, _identifier, saved);
        var older = Loose("Not saved by the run");
        var olderColumn = new Rdmp.Core.Curation.Data.Aggregation.AggregateDimension(Repository, _identifier, older);

        var result = new CohortScriptCleanup(RepositoryLocator).Remove(cohort,
            new Rdmp.Core.MapsDirectlyToDatabaseTable.IMapsDirectlyToDatabaseTable[] { cohort, saved, savedColumn });

        Assert.Multiple(() =>
        {
            Assert.That(cohort.Exists(), Is.False, "The cohort should be removed.");
            Assert.That(saved.Exists() || savedColumn.Exists(), Is.False, "The set the run saved should be removed with its column.");
            Assert.That(older.Exists() && olderColumn.Exists(), Is.True, "A set the run did not save should stay, whatever its name starts with.");
            Assert.That(result.Incomplete, Is.False);
        });
    }

    // The check follows names only inside the script, because the new cohort has no id yet. RDMP looks at every set
    // and graph of the platform. So the build says when a set got another name than the script gives.
    [TestCase(true, TestName = "TheBuildSaysWhichSetsGotAnotherNameBecauseSomethingOutsideTheCohortHadIt")]
    [TestCase(false, TestName = "TheBuildSaysNothingAboutNamesWhenEverySetGotTheNameOfTheScript")]
    public void BuildMessageAndNamesTakenOutsideTheCohort(bool taken)
    {
        var first = new Rdmp.Core.Curation.Data.Aggregation.AggregateConfiguration(Repository, _catalogue, "Placeholder one") { CountSQL = null };
        var second = new Rdmp.Core.Curation.Data.Aggregation.AggregateConfiguration(Repository, _catalogue, "Placeholder two") { CountSQL = null };

        // the memory repository numbers every object from one counter, so the build's cohort gets the next number
        var cohortId = second.ID + 1;
        if (taken)
        {
            first.Name = $"cic_{cohortId}_Wanted";
            first.SaveToDatabase();
            second.Name = $"cic_{cohortId}_People in {_catalogue.Name}";
            second.SaveToDatabase();
        }

        // one set with a rename line, and one that keeps the name RDMP gives it
        var script = Script(CreateLine, SetLine(), "RenameCohortSet AggregateConfiguration:$a1 \"Wanted\"", SetLine().Replace("$a1", "$a2"));
        var warnings = Warnings(script);
        var activator = new ShowRecorder(RepositoryLocator);
        var name = $"Names {Guid.NewGuid():N}";
        RebuildWith(activator, script, name);
        var built = Repository.GetAllObjectsWhere<CohortIdentificationConfiguration>("Name", name).Single();
        var message = activator.Shown.Single();

        Assert.Multiple(() =>
        {
            Assert.That(built.ID, Is.EqualTo(cohortId), "The fixture should know the id of the cohort the build makes.");
            Assert.That(warnings, Is.Empty, "The check cannot know these names, so it should not warn.");
            if (taken)
            {
                Assert.That(message, Does.Contain("\"Wanted (Copy 1)\", not \"Wanted\" as the script gives it"),
                    "The message should name the set with a rename line that got a copy number.");
                Assert.That(message, Does.Contain($"\"People in {_catalogue.Name} (Copy 1)\", not \"People in {_catalogue.Name}\""),
                    "The message should name the set without a rename line that got a copy number.");
                Assert.That(message, Does.Contain($"outside this cohort (aggregate {first.ID}) has the name \"cic_{cohortId}_Wanted\""),
                    "The message should say what had the name.");
            }
            else
            {
                Assert.That(message, Does.EndWith(".yaml."), $"The message should end after the file name: {message}");
            }
        });
    }

    // One sentence for each set, with the name it really has and what really has the name it asked for. The check's
    // own guess of the name is left out after a build, so no set is given two names.
    [TestCase("Wanted", TestName = "TheBuildMessageNamesTheRealHolderWhenTwoSetsAskForANameTakenOutsideTheCohort")]
    [TestCase("Wanted (Copy 1)", TestName = "TheBuildMessageNamesTheSetOfThisCohortThatTookTheCopyName")]
    public void BuildMessageWhenAnOutsideNamePushesTwoSets(string secondAsksFor)
    {
        var outside = new Rdmp.Core.Curation.Data.Aggregation.AggregateConfiguration(Repository, _catalogue, "Placeholder") { CountSQL = null };
        var cohortId = outside.ID + 1;
        outside.Name = $"cic_{cohortId}_Wanted";
        outside.SaveToDatabase();

        var script = Script(CreateLine,
            SetLine(), "RenameCohortSet AggregateConfiguration:$a1 \"Wanted\"",
            SetLine().Replace("$a1", "$a2"), $"RenameCohortSet AggregateConfiguration:$a2 \"{secondAsksFor}\"");
        var activator = new ShowRecorder(RepositoryLocator);
        var name = $"Pushed {Guid.NewGuid():N}";
        RebuildWith(activator, script, name);
        var built = Repository.GetAllObjectsWhere<CohortIdentificationConfiguration>("Name", name).Single();
        var sets = built.RootCohortAggregateContainer.GetAllAggregateConfigurationsRecursively().OrderBy(s => s.ID).ToArray();
        var message = activator.Shown.Single();
        var secondIs = secondAsksFor == "Wanted" ? "Wanted (Copy 2)" : "Wanted (Copy 1) (Copy 1)";

        Assert.Multiple(() =>
        {
            Assert.That(built.ID, Is.EqualTo(cohortId), "The fixture should know the id of the cohort the build makes.");
            Assert.That(sets.Select(s => s.Name), Is.EqualTo(new[] { $"cic_{cohortId}_Wanted (Copy 1)", $"cic_{cohortId}_{secondIs}" }));
            Assert.That(message, Does.Contain($"Set {sets[0].ID} is called \"Wanted (Copy 1)\", not \"Wanted\"").And.Contain($"(aggregate {outside.ID})"),
                "The first set's sentence should name the outside object that has the name.");
            Assert.That(message, Does.Contain($"Set {sets[1].ID} is called \"{secondIs}\", not \"{secondAsksFor}\""),
                "The second set's sentence should give the name it really has.");
            Assert.That(message, secondAsksFor == "Wanted"
                    ? Does.Contain($"Set {sets[1].ID} is called").And.Contain($"(aggregate {outside.ID}) has the name \"cic_{cohortId}_Wanted\"")
                    : Does.Contain($"Set {sets[0].ID} of this cohort has that name"),
                "The second set's sentence should say what really has the name it asked for.");
            Assert.That(message, Does.Not.Contain("The build calls set"), "The check's guess of the name should not be in the message after a build.");
        });
    }

    // Another task of the same RDMP program, for example an extraction in the desktop client, saves through the
    // same repository while a line of the build runs. The build did not make that object.
    [TestCase(true, TestName = "AFailedBuildLeavesWhatAnotherThreadSavedWhileALineRan")]
    [TestCase(false, TestName = "AFailedBuildLeavesAnObjectOfAKindNoBuildMakesThatWasSavedOnItsOwnThread")]
    public void AFailedBuildLeavesWhatItDidNotMake(bool onAnotherThread)
    {
        var buildThread = Environment.CurrentManagedThreadId;
        var saved = new List<Rdmp.Core.MapsDirectlyToDatabaseTable.Revertable.IRevertable>();
        Exception savingFailed = null;
        void SaveSomethingElse()
        {
            try
            {
                if (onAnotherThread)
                {
                    var graph = new Rdmp.Core.Curation.Data.Aggregation.AggregateConfiguration(Repository, _catalogue, "Monthly counts") { CountSQL = null };
                    graph.SaveToDatabase();
                    saved.Add(graph);
                    saved.Add(new Rdmp.Core.Curation.Data.Aggregation.AggregateDimension(Repository, _identifier, graph));
                }
                else
                {
                    saved.Add(new Catalogue(Repository, $"Saved for another purpose {Guid.NewGuid():N}"));
                }
            }
            catch (Exception e)
            {
                savingFailed = e;
            }
        }

        void WhenTheBuildSavesItsCohort(object sender, Rdmp.Core.MapsDirectlyToDatabaseTable.IMapsDirectlyToDatabaseTableEventArgs e)
        {
            if (e.Object is not CohortIdentificationConfiguration || Environment.CurrentManagedThreadId != buildThread || saved.Count > 0)
                return;

            if (!onAnotherThread)
            {
                SaveSomethingElse();
                return;
            }

            var other = new System.Threading.Thread(SaveSomethingElse);
            other.Start();
            if (!other.Join(TimeSpan.FromSeconds(20)))
                savingFailed = new TimeoutException("The other thread did not finish.");
        }

        var before = Counts();
        Repository.Inserting += WhenTheBuildSavesItsCohort;
        CohortScriptRebuildException failure;
        try
        {
            failure = Assert.Throws<CohortScriptRebuildException>(() =>
                Rebuild(Script(CreateLine, SetLine(), "SetTopX AggregateConfiguration:$a1 0 null Descending"), $"Fails {Guid.NewGuid():N}"));
        }
        finally
        {
            Repository.Inserting -= WhenTheBuildSavesItsCohort;
        }

        Assert.Multiple(() =>
        {
            Assert.That(savingFailed, Is.Null, "The fixture should save its own objects.");
            Assert.That(saved, Is.Not.Empty, "The fixture should save something while the build's first line runs.");
            Assert.That(failure.CommandRefusal, Is.EqualTo(CohortScriptRefusal.BadRowCount));
            Assert.That(saved.Select(o => o.Exists()), Is.All.True, "What the build did not make should still be there after its clean-up.");
            Assert.That(failure.Cleanup?.Incomplete, Is.False);
            var expected = new Dictionary<string, int>(before);
            if (onAnotherThread)
            {
                expected["sets"]++;
                expected["columns"]++;
            }

            Assert.That(Counts(), Is.EqualTo(expected), "Nothing of the failed build should be left.");
        });
    }

    // RDMP deletes a container and the containers below it, and leaves their sets outside the cohort
    [TestCase(false, TestName = "TheCheckRefusesADeleteOfAContainerThatHoldsASet")]
    [TestCase(true, TestName = "TheCheckRefusesADeleteOfAContainerWithASetInAContainerBelowIt")]
    public void TheCheckRefusesADeleteThatLeavesASetBehind(bool below)
    {
        var lines = below
            ? new[] { CreateLine, "AddCohortSubContainer CohortAggregateContainer:$c2 => $c4", SetLine().Replace("CohortAggregateContainer:$c2", "CohortAggregateContainer:$c4") }
            : new[] { CreateLine, SetLine() };

        var problems = Check(Script(lines.Append("Delete CohortAggregateContainer:$c2").ToArray()));
        var remedy = Script(lines.Append("Delete CohortAggregateContainer:$c3").ToArray());

        Assert.Multiple(() =>
        {
            Assert.That(problems.Select(p => (p.Reason, p.FileLine)), Is.EqualTo(new[] { (CohortScriptRefusal.DeleteLeavesASetBehind, lines.Length + 3) }),
                "The check should refuse the Delete line.");
            Assert.That(problems.Single().Message, Does.Contain("holds set $a1").And.Contain("Delete only a container that holds no set"));
            Assert.That(Check(remedy), Is.Empty, "The message's remedy, a delete of a container without a set, should pass the check.");
            Assert.That(() => Rebuild(remedy, $"Remedy {Guid.NewGuid():N}"), Throws.Nothing, "The script with the remedy should build.");
        });
    }

    // RDMP deletes the containers below a deleted container too
    [Test]
    public void TheCheckRefusesALineThatUsesAContainerBelowADeletedOne()
    {
        var problems = Check(Script(CreateLine,
            "AddCohortSubContainer CohortAggregateContainer:$c2 => $c4",
            "Delete CohortAggregateContainer:$c2",
            "Set CohortAggregateContainer:$c4 Operation INTERSECT"));

        Assert.That(problems.Select(p => (p.Reason, p.FileLine)), Is.EqualTo(new[] { (CohortScriptRefusal.HandleUsedAfterDelete, 6) }),
            "A line that uses a container below a deleted one should be refused before the build.");
    }

    // RDMP keeps a set whose name is only its prefix, or the prefix and spaces
    [TestCase("", TestName = "ASetWhoseNameIsOnlyRdmpsPrefixIsExportedCheckedAndRebuilt")]
    [TestCase("   ", TestName = "ASetWhoseNameIsRdmpsPrefixAndSpacesIsExportedCheckedAndRebuilt")]
    public void ASetWithNoNameAfterThePrefixIsExportedCheckedAndRebuilt(string name)
    {
        var original = CohortWithSetsNamed(name);
        var document = new BuildScriptWriter(original, RepositoryLocator).Document();

        var rebuilt = RoundTrip(original);

        Assert.Multiple(() =>
        {
            Assert.That(Check(document), Is.Empty, "The check should pass what the export wrote.");
            Assert.That(rebuilt.RootCohortAggregateContainer.GetAggregateConfigurations().Single().Name, Is.EqualTo($"cic_{rebuilt.ID}_{name}"),
                "The rebuilt set should have the same name after its prefix.");
            Assert.That(RenamesIn(rebuilt), Is.EqualTo(new[] { name }), "A second export should write the same name.");
        });
    }

    [Test]
    public void TheCheckRefusesARenameLineWithoutAName()
    {
        var problems = Check(Script(CreateLine, SetLine(), "RenameCohortSet AggregateConfiguration:$a1 null"));

        Assert.Multiple(() =>
        {
            Assert.That(problems.Select(p => (p.Reason, p.FileLine)), Is.EqualTo(new[] { (CohortScriptRefusal.EmptyName, 5) }),
                "The check should refuse what the line itself refuses.");
            Assert.That(Check(Script(CreateLine, SetLine(), "RenameCohortSet AggregateConfiguration:$a1 \"A name\"")), Is.Empty,
                "The message's remedy, a name in double quotes, should pass the check.");
        });
    }

    // a caller that asks again after a refusal must not get the lines written before the refusal
    [Test]
    public void AWriterThatRefusedACohortRefusesAgainOnASecondCall()
    {
        var original = CohortWithSetsNamed("Short", new string('n', 600));
        var writer = new BuildScriptWriter(original, RepositoryLocator);

        Assert.Multiple(() =>
        {
            Assert.That(() => writer.Document(), Throws.TypeOf<CohortScriptExportException>());
            Assert.That(() => writer.Document(), Throws.TypeOf<CohortScriptExportException>(), "A second call should refuse again.");
            Assert.That(() => writer.Lines(), Throws.TypeOf<CohortScriptExportException>());
            Assert.That(() => writer.Notes(), Throws.TypeOf<CohortScriptExportException>());
        });
    }

    // YAML allows neither of the first two characters in a file. A whole character pair, such as an emoji, is allowed.
    [Test]
    public void ASetNameWithCharactersYamlDoesNotAllowIsWrittenWithEscapesAndRebuilt()
    {
        var name = "a\uFFFEb\uFFFFe\uD83D\uDE00f";
        var original = CohortWithSetsNamed(name);

        var document = new BuildScriptWriter(original, RepositoryLocator).Document();
        var problems = new List<CohortScriptProblem>();
        CohortScriptReader.Read(document, problems);
        var rebuilt = RoundTrip(original);

        Assert.Multiple(() =>
        {
            Assert.That(document, Does.Contain(@"a\uFFFEb\uFFFFe").And.Contain("e\uD83D\uDE00f"),
                "Each character YAML does not allow should be an escape, and the whole pair should be written as it is.");
            Assert.That(() => new System.Text.UTF8Encoding(false, true).GetBytes(document), Throws.Nothing, "The script should be writable as UTF-8.");
            Assert.That(problems, Is.Empty, "The plugin should read its own script.");
            Assert.That(rebuilt.RootCohortAggregateContainer.GetAggregateConfigurations().Single().Name, Is.EqualTo($"cic_{rebuilt.ID}_{name}"),
                "The rebuilt set should have the name, character for character.");
        });
    }

    // RDMP marks a parameter with a reserved name as a problem in its tree, but saves it and uses it
    [Test]
    public void AFilterParameterWithANameRdmpReservesSurvivesARoundTrip()
    {
        var original = new CohortIdentificationConfiguration(Repository, $"Reserved name {Guid.NewGuid():N}");
        original.CreateRootContainerIfNotExists();
        var set = new Rdmp.Core.Curation.Data.Aggregation.AggregateConfiguration(Repository, _catalogue, "Set") { CountSQL = null };
        set.SaveToDatabase();
        _ = new Rdmp.Core.Curation.Data.Aggregation.AggregateDimension(Repository, _identifier, set);
        original.EnsureNamingConvention(set);
        original.RootCohortAggregateContainer.AddChild(set, 0);
        var container = new Rdmp.Core.Curation.Data.Aggregation.AggregateFilterContainer(Repository, FilterContainerOperation.AND);
        set.RootFilterContainer_ID = container.ID;
        set.SaveToDatabase();
        var filter = new Rdmp.Core.Curation.Data.Aggregation.AggregateFilter(Repository, "In the project", container) { WhereSQL = "project = @projectnumber" };
        filter.SaveToDatabase();
        var parameter = filter.GetFilterFactory().CreateNewParameter(filter, "DECLARE @projectnumber AS int");
        parameter.Value = "7";
        parameter.SaveToDatabase();
        Assert.That(AnyTableSqlParameter.HasProhibitedName(parameter), Is.True, "The fixture should use a name RDMP reserves.");

        var rebuilt = RoundTrip(original);

        var made = rebuilt.RootCohortAggregateContainer.GetAggregateConfigurations().Single()
            .RootFilterContainer.GetFilters().Single().GetAllParameters().Single();
        Assert.Multiple(() =>
        {
            Assert.That(made.ParameterSQL, Is.EqualTo("DECLARE @projectnumber AS int"));
            Assert.That(made.Value, Is.EqualTo("7"));
        });
    }

    [Test]
    public void MarkerLikeTextOutsideSqlSurvivesARoundTrip()
    {
        var original = new CohortIdentificationConfiguration(Repository, $"Marker text {Guid.NewGuid():N}")
        {
            Description = "Literal {$j999} in notes"
        };
        original.SaveToDatabase();
        original.CreateRootContainerIfNotExists();

        Assert.That(RoundTrip(original).Description, Is.EqualTo("Literal {$j999} in notes"),
            "Markers belong to SQL; other text keeps them as they are.");
    }

    [Test]
    public void AnEntryOfCommandsThatIsNotALineIsRefused()
    {
        var text = $"cohort-script-format: \"1\"\nCommands:\n  - {YamlText.DoubleQuoted(CreateLine)}\n" +
                   "  - command: \"Set CohortAggregateContainer:$c2 IsDisabled true\"\n";

        var problems = Check(text);

        Assert.That(problems.Select(p => (p.FileLine, p.Reason)), Has.Member((4, CohortScriptRefusal.NotALine)));
    }

    [Test]
    public void AnIdentifierColumnTheCatalogueDoesNotHaveIsRefusedBeforeTheBuild()
    {
        var line = $"AddCatalogueToCohortSet CohortAggregateContainer:$c2 Catalogue:{_catalogue.ID} \"{_catalogue.Name}\" \"no_such_column\" false => $a1 $a1.no_such_column";

        Assert.That(Check(Script(CreateLine, line)).Select(p => p.Reason), Has.Member(CohortScriptRefusal.UnknownIdentifierColumn));
    }

    [Test]
    public void AProjectSpecificCatalogueNeedsALinkLineBeforeIt()
    {
        var project = WhenIHaveA<Project>();
        var dataset = new ExtractableDataSet(Repository, _catalogue);
        _ = new ExtractableDataSetProject(Repository, dataset, project);
        var link = $"LinkCohortToProject CohortIdentificationConfiguration:$cic1 Project:{project.ID} \"{project.Name}\"";

        Assert.Multiple(() =>
        {
            Assert.That(Check(Script(CreateLine, SetLine())).Select(p => p.Reason), Has.Member(CohortScriptRefusal.ProjectNotLinkedInScript));
            Assert.That(Check(Script(CreateLine, link, SetLine())).Select(p => p.Reason), Has.No.Member(CohortScriptRefusal.ProjectNotLinkedInScript));
        });
    }

    [Test]
    public void FiltersWithNamesOrSqlThatRdmpWouldMisreadSurviveARoundTrip()
    {
        var published = new ExtractionFilter(Repository, "Published", _identifier) { WhereSQL = "1 = 0" };
        published.SaveToDatabase();
        var original = new CohortIdentificationConfiguration(Repository, $"Odd filters {Guid.NewGuid():N}") { Description = "Catalogue:987654" };
        original.SaveToDatabase();
        original.CreateRootContainerIfNotExists();
        var set = new Rdmp.Core.Curation.Data.Aggregation.AggregateConfiguration(Repository, _catalogue, "S") { CountSQL = null };
        set.SaveToDatabase();
        _ = new Rdmp.Core.Curation.Data.Aggregation.AggregateDimension(Repository, _identifier, set);
        original.EnsureNamingConvention(set);
        original.RootCohortAggregateContainer.AddChild(set, 0);
        var fc = new Rdmp.Core.Curation.Data.Aggregation.AggregateFilterContainer(Repository, FilterContainerOperation.AND);
        set.RootFilterContainer_ID = fc.ID;
        set.SaveToDatabase();
        var expected = new (string Name, string Sql)[]
        {
            ($"ExtractionFilter:{published.ID}", "1 = 1"), ("null", "NULL"), ("No SQL", null)
        };
        foreach (var (name, sql) in expected)
            new Rdmp.Core.Curation.Data.Aggregation.AggregateFilter(Repository, name, fc) { WhereSQL = sql, IsDisabled = sql == null }
                .SaveToDatabase();

        var saved = fc.GetFilters().Select(f => (f.Name, f.WhereSQL)).ToArray();
        var rebuilt = RoundTrip(original);
        var filters = rebuilt.RootCohortAggregateContainer.GetAggregateConfigurations().Single().RootFilterContainer.GetFilters();

        Assert.Multiple(() =>
        {
            Assert.That(saved.Take(3), Is.EqualTo(expected.Take(3)), "The first three filters should be saved as given.");
            Assert.That(filters.Select(f => (f.Name, f.WhereSQL)), Is.EquivalentTo(saved),
                "Every filter should come back with exactly its saved name and SQL, including none.");
            Assert.That(rebuilt.Description, Is.EqualTo("Catalogue:987654"), "A description that looks like a reference stays text.");
        });
    }

    [TestCase("null", TestName = "AFilterWithoutANameIsRefused(null)")]
    [TestCase("\"   \"", TestName = "AFilterWithoutANameIsRefused(spaces)")]
    public void AFilterWithoutANameIsRefused(string name)
    {
        var script = Script(CreateLine, SetLine(), "AddNewFilterContainer AggregateConfiguration:$a1 => $fc1",
            $"AddCohortFilter AggregateFilterContainer:$fc1 {name} \"1 = 1\" => $f1");

        var e = Assert.Throws<CohortScriptRebuildException>(() => Rebuild(script, $"No name {Guid.NewGuid():N}"));

        Assert.That(e.CommandRefusal, Is.EqualTo(CohortScriptRefusal.MissingArgument),
            "RDMP requires a filter name, so the command refuses a missing or blank one.");
    }

    [Test]
    public void AYamlAliasInCommandsIsRefused()
    {
        var text = "cohort-script-format: \"1\"\nexported-from:\n  cohort-name: &disable \"Set CohortAggregateContainer:$c2 IsDisabled true\"\n" +
                   $"Commands:\n  - {YamlText.DoubleQuoted(CreateLine)}\n  - *disable\n";

        Assert.That(Check(text).Select(p => (p.FileLine, p.Reason)), Has.Member((6, CohortScriptRefusal.NotALine)));
    }

    [Test]
    public void ABareNullWhereAPlainWordBelongsIsRefused()
    {
        Assert.That(Check(Script(CreateLine, "Set CohortAggregateContainer:$c2 IsDisabled null")).Select(p => p.Reason),
            Has.Member(CohortScriptRefusal.WrongArgumentKind));
    }

    // ---- step 4b: clean-up, the delete prompt, renamed objects

    [Test]
    public void AFailedRebuildLeavesNothingBehind()
    {
        var project = WhenIHaveA<Project>();
        var original = RichCohort(project);
        var script = new BuildScriptWriter(original, RepositoryLocator).Document();
        var link = $"LinkCohortToProject CohortIdentificationConfiguration:$cic{original.ID} Project:{project.ID} \"{project.Name}\"";
        script += $"  - {YamlText.DoubleQuoted(link)}\n";   // a second link to the same project, refused at the end
        var before = Counts();

        var e = Assert.Throws<CohortScriptRebuildException>(() => Rebuild(script, $"Fails at the end {Guid.NewGuid():N}"));

        Assert.Multiple(() =>
        {
            Assert.That(e.CommandRefusal, Is.EqualTo(CohortScriptRefusal.AlreadyLinked));
            Assert.That(e.Message, Does.Contain("was removed"));
            Assert.That(Counts(), Is.EqualTo(before), "Every object the rebuild made should be removed again.");
        });
    }

    [Test]
    public void TheCleanUpLeavesOtherCohortsAlone()
    {
        var project = WhenIHaveA<Project>();
        var bystander = RichCohort(project);
        var bystanderSets = bystander.RootCohortAggregateContainer.GetAllAggregateConfigurationsRecursively().Count;
        // a copy of the bystander that fails on its last line, a second link to the same project
        var script = new BuildScriptWriter(bystander, RepositoryLocator).Document() +
                     $"  - {YamlText.DoubleQuoted($"LinkCohortToProject CohortIdentificationConfiguration:$cic{bystander.ID} Project:{project.ID} \"{project.Name}\"")}\n";

        Assert.Throws<CohortScriptRebuildException>(() => Rebuild(script, $"Fails {Guid.NewGuid():N}"));

        Assert.Multiple(() =>
        {
            Assert.That(bystander.Exists(), Is.True, "The original cohort should not be touched.");
            Assert.That(bystander.RootCohortAggregateContainer.GetAllAggregateConfigurationsRecursively(), Has.Count.EqualTo(bystanderSets));
        });
    }

    [Test]
    public void AGuiRebuildAsksNothingAndRestoresTheDeleteSetting()
    {
        var activator = new PromptRefusingActivator(RepositoryLocator) { InteractiveDeletes = true };
        var script = Script(CreateLine, SetLine(), "Delete CohortAggregateContainer:$c3");

        RebuildWith(activator, script, $"GUI {Guid.NewGuid():N}");
        // an operation RDMP does not have passes the check (a plain word) and fails at the rebuild, after the delete
        Assert.Throws<CohortScriptRebuildException>(() =>
            RebuildWith(activator, Script(CreateLine, "Delete CohortAggregateContainer:$c3", "Set CohortAggregateContainer:$c2 Operation FROBNICATE"),
                $"GUI fails {Guid.NewGuid():N}"));

        Assert.Multiple(() =>
        {
            Assert.That(activator.Prompts, Is.Empty, "The rebuild should not ask to confirm the deletes it makes.");
            Assert.That(activator.InteractiveDeletes, Is.True, "The delete setting should be restored, also after a failure.");
        });
    }

    // the check refuses this script, so the runner meets it only if the check misses a case; its message should
    // then say that the object is gone, not that no constructor fits
    [Test]
    public void TheRunnerSaysWhenAHandlesObjectNoLongerExists()
    {
        var problems = new List<CohortScriptProblem>();
        var lines = CohortScriptReader.Read(Script(CreateLine, "Delete CohortAggregateContainer:$c3", "Delete CohortAggregateContainer:$c3"), problems);
        var runner = new CohortScriptRunner(new ConsoleInputManager(RepositoryLocator, ThrowImmediatelyCheckNotifier.Quiet) { DisallowInput = true },
            $"Runner {Guid.NewGuid():N}");

        var e = Assert.Throws<CohortScriptRebuildException>(() => runner.Run(lines));

        Assert.That(e!.Message, Does.Contain("no longer exists"));
    }

    [Test]
    public void ARenamedCatalogueIsRefusedUnlessTheOptionAcceptsIt()
    {
        var script = Script(CreateLine, SetLine("\"Its old name\""));
        var name = $"Renamed {Guid.NewGuid():N}";

        // the message's remedy is the option this test then applies
        Assert.That(() => Rebuild(script, name), Throws.TypeOf<CohortScriptProblemsException>()
            .With.Message.Contains("acceptRenamedObjects true"));

        RebuildWith(new ConsoleInputManager(RepositoryLocator, ThrowImmediatelyCheckNotifier.Quiet) { DisallowInput = true },
            script, name, acceptRenamed: true);
        Assert.That(Repository.GetAllObjectsWhere<CohortIdentificationConfiguration>("Name", name), Has.Length.EqualTo(1),
            "With the option, the cohort should be built from the renamed catalogue.");
    }

    // the create line fails inside RDMP's command, after the object is saved and before the command returns, so the
    // runner has not bound the cohort yet: it knows what to remove only from what the line saved
    [TestCase(false, TestName = "ACreateLineThatFailsAfterSavingTheCohortLeavesNothingBehind")]
    [TestCase(true, TestName = "ACreateLineThatFailsAfterSavingAnAutomaticContainerLeavesNothingBehind")]
    public void ACreateLineThatFailsAfterSavingLeavesNothingBehind(bool failAtAContainer)
    {
        var repository = new FaultyRepository();
        var locator = new Rdmp.Core.Repositories.RepositoryProvider(repository);
        var throwaway = WhenIHaveA(repository, out _, out var first);
        var catalogue = throwaway.Catalogue;
        first.IsExtractionIdentifier = true;
        first.SaveToDatabase();
        throwaway.DeleteInDatabase();
        var bystander = new CohortIdentificationConfiguration(repository, $"Bystander {Guid.NewGuid():N}");
        bystander.CreateRootContainerIfNotExists();
        var counts = CountsIn(repository);

        var containers = 0;
        repository.FailAfterInsert = o =>
            (failAtAContainer ? o is CohortAggregateContainer && ++containers == 2 : o is CohortIdentificationConfiguration)
                ? new InvalidOperationException("A failure after RDMP saved the object.")
                : null;
        var activator = new RecordingActivator(locator);
        var set = $"AddCatalogueToCohortSet CohortAggregateContainer:$c2 Catalogue:{catalogue.ID} \"{catalogue.Name}\" \"{first.GetRuntimeName()}\" false => $a1 $a1.{first.GetRuntimeName()}";

        var e = Assert.Throws<CohortScriptRebuildException>(() =>
            RebuildWith(activator, Script(CreateLine, set), $"Fails in create {Guid.NewGuid():N}"));

        Assert.Multiple(() =>
        {
            Assert.That(e!.Message, Does.StartWith("Line 3 of the build script").And.Contain("A failure after RDMP saved the object"),
                "The error should name the create line.");
            Assert.That(e.Message, Does.Contain("was removed"), "The message should say the cohort RDMP saved was removed.");
            Assert.That(CountsIn(repository), Is.EqualTo(counts), "Nothing the line saved should be left, and no later line should have run.");
            Assert.That(repository.StillExists(bystander), Is.True, "Another cohort should be untouched.");
            Assert.That(activator.Published, Is.Empty, "A complete clean-up should not refresh RDMP.");
        });
    }

    [Test]
    public void AFailedRebuildRemovesOnlyItsOwnCohortWhenAnotherSessionUsedTheSameName()
    {
        var project = WhenIHaveA<Project>();
        var name = $"Same name {Guid.NewGuid():N}";
        CohortIdentificationConfiguration other = null;
        var activator = new FailingActivator(RepositoryLocator)
        {
            // between this rebuild's check and its create line, another session makes a cohort with the same name
            WhenTheRebuildStarts = () =>
            {
                other = new CohortIdentificationConfiguration(Repository, name);
                other.CreateRootContainerIfNotExists();
            }
        };
        var link = $"LinkCohortToProject CohortIdentificationConfiguration:$cic1 Project:{project.ID} \"{project.Name}\"";

        Assert.Throws<CohortScriptRebuildException>(() => RebuildWith(activator, Script(CreateLine, link, link), name));

        var left = Repository.GetAllObjectsWhere<CohortIdentificationConfiguration>("Name", name);
        Assert.That(left.Select(c => c.ID), Is.EqualTo(new[] { other.ID }),
            "Only this rebuild's cohort should be removed; the other session's cohort of the same name stays.");
    }

    [Test]
    public void ARebuildBindsTheCohortItMadeEvenWhenAnotherSessionUsedTheSameName()
    {
        var name = $"Same name {Guid.NewGuid():N}";
        CohortIdentificationConfiguration other = null;
        var activator = new FailingActivator(RepositoryLocator)
        {
            WhenTheRebuildStarts = () =>
            {
                other = new CohortIdentificationConfiguration(Repository, name);
                other.CreateRootContainerIfNotExists();
            }
        };

        RebuildWith(activator, Script(CreateLine, SetLine()), name);

        var mine = Repository.GetAllObjectsWhere<CohortIdentificationConfiguration>("Name", name).Single(c => c.ID != other.ID);
        Assert.Multiple(() =>
        {
            Assert.That(mine.RootCohortAggregateContainer.GetAllAggregateConfigurationsRecursively(), Has.Count.EqualTo(1),
                "The set should be in the cohort this rebuild made.");
            Assert.That(other.RootCohortAggregateContainer.GetAllAggregateConfigurationsRecursively(), Is.Empty,
                "The other session's cohort should be untouched.");
        });
    }

    [Test]
    public void TheDeleteSettingIsRestoredWhenTheRebuildCannotStart()
    {
        var activator = new FailingActivator(RepositoryLocator) { FailOnGetDelegates = true, InteractiveDeletes = true };

        Assert.That(() => RebuildWith(activator, Script(CreateLine), $"Cannot start {Guid.NewGuid():N}"), Throws.Exception);
        Assert.That(activator.InteractiveDeletes, Is.True, "The delete setting should be restored even when the rebuild fails to start.");
    }

    /// <summary>An activator that fails at a chosen point, once, to test the rebuild's failure paths.</summary>
    /// <summary>Keeps the messages the build shows.</summary>
    private sealed class ShowRecorder : ConsoleInputManager
    {
        public List<string> Shown { get; } = new();

        public ShowRecorder(Rdmp.Core.Repositories.IRDMPPlatformRepositoryServiceLocator locator)
            : base(locator, ThrowImmediatelyCheckNotifier.Quiet)
        {
            DisallowInput = true;
        }

        public override void Show(string title, string message) => Shown.Add(message);
    }

    private sealed class FailingActivator : ConsoleInputManager
    {
        public bool FailOnGetDelegates { get; set; }

        /// <summary>Runs once when the rebuild starts, after its check: another session acting in between.</summary>
        public Action WhenTheRebuildStarts { get; set; }

        public FailingActivator(Rdmp.Core.Repositories.IRDMPPlatformRepositoryServiceLocator locator)
            : base(locator, ThrowImmediatelyCheckNotifier.Quiet)
        {
            DisallowInput = true;
        }

        public override List<Rdmp.Core.CommandExecution.CommandInvokerDelegate> GetDelegates()
        {
            if (FailOnGetDelegates)
                throw new InvalidOperationException("A failure while the rebuild starts.");
            var action = WhenTheRebuildStarts;
            WhenTheRebuildStarts = null;
            action?.Invoke();
            return base.GetDelegates();
        }
    }

    // a cohort with a set, a filter tree with a parameter and a source, a patient index table joined by the set,
    // a forced join, Top X, a cohort parameter and a project link
    private CohortIdentificationConfiguration RichCohort(Project project)
    {
        var cic = new CohortIdentificationConfiguration(Repository, $"Rich {Guid.NewGuid():N}");
        cic.CreateRootContainerIfNotExists();
        _ = new ProjectCohortIdentificationConfigurationAssociation(Repository, project, cic);
        new AnyTableSqlParameter(Repository, cic, "DECLARE @start AS date") { Value = "'2015-01-01'" }.SaveToDatabase();

        var pit = new Rdmp.Core.Curation.Data.Aggregation.AggregateConfiguration(Repository, _catalogue, "PIT") { CountSQL = null };
        pit.SaveToDatabase();
        _ = new Rdmp.Core.Curation.Data.Aggregation.AggregateDimension(Repository, _identifier, pit);
        cic.EnsureNamingConvention(pit);
        var joinable = new Rdmp.Core.Curation.Data.Cohort.Joinables.JoinableCohortAggregateConfiguration(Repository, cic, pit);

        var set = new Rdmp.Core.Curation.Data.Aggregation.AggregateConfiguration(Repository, _catalogue, "Set") { CountSQL = null };
        set.SaveToDatabase();
        _ = new Rdmp.Core.Curation.Data.Aggregation.AggregateDimension(Repository, _identifier, set);
        cic.EnsureNamingConvention(set);
        cic.RootCohortAggregateContainer.AddChild(set, 0);
        joinable.AddUser(set);
        Repository.AggregateForcedJoinManager.CreateLinkBetween(set, ForcedJoinTable.JoinedTo(Repository, _identifier));
        new Rdmp.Core.Curation.Data.AggregateTopX(Repository, set, 10).SaveToDatabase();
        new AnyTableSqlParameter(Repository, set, "DECLARE @window AS int") { Value = "90" }.SaveToDatabase();
        var fc = new Rdmp.Core.Curation.Data.Aggregation.AggregateFilterContainer(Repository, FilterContainerOperation.AND);
        set.RootFilterContainer_ID = fc.ID;
        set.SaveToDatabase();
        var filter = new Rdmp.Core.Curation.Data.Aggregation.AggregateFilter(Repository, "F", fc) { WhereSQL = "x = @code" };
        filter.SaveToDatabase();
        var parameter = filter.GetFilterFactory().CreateNewParameter(filter, "DECLARE @code AS varchar(5)");
        parameter.Value = "'A'";
        parameter.SaveToDatabase();
        var child = new Rdmp.Core.Curation.Data.Aggregation.AggregateFilterContainer(Repository, FilterContainerOperation.OR);
        fc.AddChild(child);
        new Rdmp.Core.Curation.Data.Aggregation.AggregateFilter(Repository, "G", child) { WhereSQL = "y = 1" }.SaveToDatabase();
        return cic;
    }

    private Dictionary<string, int> Counts() => CountsIn(Repository);

    private static Dictionary<string, int> CountsIn(MemoryDataExportRepository repository) => new()
    {
        ["cohorts"] = repository.GetAllObjects<CohortIdentificationConfiguration>().Length,
        ["containers"] = repository.GetAllObjects<CohortAggregateContainer>().Length,
        ["sets"] = repository.GetAllObjects<Rdmp.Core.Curation.Data.Aggregation.AggregateConfiguration>().Length,
        ["columns"] = repository.GetAllObjects<Rdmp.Core.Curation.Data.Aggregation.AggregateDimension>().Length,
        ["filter containers"] = repository.GetAllObjects<Rdmp.Core.Curation.Data.Aggregation.AggregateFilterContainer>().Length,
        ["filters"] = repository.GetAllObjects<Rdmp.Core.Curation.Data.Aggregation.AggregateFilter>().Length,
        ["filter parameters"] = repository.GetAllObjects<Rdmp.Core.Curation.Data.Aggregation.AggregateFilterParameter>().Length,
        ["other parameters"] = repository.GetAllObjects<AnyTableSqlParameter>().Length,
        ["patient index tables"] = repository.GetAllObjects<Rdmp.Core.Curation.Data.Cohort.Joinables.JoinableCohortAggregateConfiguration>().Length,
        ["join uses"] = repository.GetAllObjects<Rdmp.Core.Curation.Data.Cohort.Joinables.JoinableCohortAggregateConfigurationUse>().Length,
        ["top x"] = repository.GetAllObjects<Rdmp.Core.Curation.Data.AggregateTopX>().Length,
        ["project links"] = repository.GetAllObjects<ProjectCohortIdentificationConfigurationAssociation>().Length
    };

    private void RebuildWith(Rdmp.Core.CommandExecution.IBasicActivateItems activator, string text, string name, bool acceptRenamed = false)
    {
        var file = new FileInfo(Path.Join(Path.GetTempPath(), $"rdmp-cohortscript-{Guid.NewGuid()}.yaml"));
        File.WriteAllText(file.FullName, text);
        try
        {
            new ExecuteCommandBuildCohortFromScript(activator, file, name, acceptRenamed).Execute();
        }
        finally
        {
            file.Delete();
        }
    }

    // ---- helpers

    private CohortIdentificationConfiguration RoundTrip(CohortIdentificationConfiguration original)
    {
        var name = $"{original.Name} (rebuilt)";
        Rebuild(new BuildScriptWriter(original, RepositoryLocator).Document(), name);
        return Repository.GetAllObjectsWhere<CohortIdentificationConfiguration>("Name", name).Single();
    }

    private string[] RenamesIn(CohortIdentificationConfiguration cic) =>
        CohortScriptReader.Read(new BuildScriptWriter(cic, RepositoryLocator).Document(), new List<CohortScriptProblem>())
            .Where(l => l.Parsed.Command == "RenameCohortSet").Select(l => l.Parsed.Arguments[1].Text).ToArray();

    private static string Script(params string[] lines) =>
        "cohort-script-format: \"1\"\nCommands:\n" + string.Concat(lines.Select(l => $"  - {YamlText.DoubleQuoted(l)}\n"));

    private List<CohortScriptProblem> Check(string text, string newName = null)
    {
        var problems = new List<CohortScriptProblem>();
        var lines = CohortScriptReader.Read(text, problems);
        new CohortScriptChecker(RepositoryLocator, problems).Check(lines, newName ?? $"Checked {Guid.NewGuid():N}");
        return problems;
    }

    // gives the sets their names as stored, prefix included, the way a person does who renames a set and keeps the prefix
    private CohortIdentificationConfiguration CohortWithSetsNamed(params string[] names)
    {
        var cohort = new CohortIdentificationConfiguration(Repository, $"Named sets {Guid.NewGuid():N}");
        cohort.CreateRootContainerIfNotExists();
        for (var order = 0; order < names.Length; order++)
        {
            var set = new Rdmp.Core.Curation.Data.Aggregation.AggregateConfiguration(Repository, _catalogue, $"cic_{cohort.ID}_{names[order]}") { CountSQL = null };
            set.SaveToDatabase();
            _ = new Rdmp.Core.Curation.Data.Aggregation.AggregateDimension(Repository, _identifier, set);
            cohort.RootCohortAggregateContainer.AddChild(set, order);
        }

        return cohort;
    }

    // the shortest prefix a cohort built now can get: its id is higher than every cohort's
    private string NewPrefix() =>
        $"cic_{Repository.GetAllObjects<CohortIdentificationConfiguration>().Select(c => c.ID).DefaultIfEmpty(0).Max() + 1}_";

    private List<CohortScriptProblem> Warnings(string text)
    {
        var problems = new List<CohortScriptProblem>();
        var lines = CohortScriptReader.Read(text, problems);
        var checker = new CohortScriptChecker(RepositoryLocator, problems);
        checker.Check(lines, $"Checked {Guid.NewGuid():N}");
        return checker.Warnings;
    }

    private void Rebuild(string text, string name)
    {
        var file = new FileInfo(Path.Join(Path.GetTempPath(), $"rdmp-cohortscript-{Guid.NewGuid()}.yaml"));
        File.WriteAllText(file.FullName, text);
        try
        {
            var activator = new ConsoleInputManager(RepositoryLocator, ThrowImmediatelyCheckNotifier.Quiet) { DisallowInput = true };
            new ExecuteCommandBuildCohortFromScript(activator, file, name).Execute();
        }
        finally
        {
            file.Delete();
        }
    }
}
