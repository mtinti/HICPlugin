// Copyright (c) The University of Dundee 2024-2024
// This file is part of the Research Data Management Platform (RDMP).
// RDMP is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.
// RDMP is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details.
// You should have received a copy of the GNU General Public License along with RDMP. If not, see <https://www.gnu.org/licenses/>.

using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using FAnsi;
using FAnsi.Discovery;
using NUnit.Framework;
using Rdmp.Core.CommandLine.Interactive;
using Rdmp.Core.Curation.Data;
using Rdmp.Core.Curation.Data.Aggregation;
using Rdmp.Core.Curation.Data.Cohort;
using Rdmp.Core.Curation.Data.Cohort.Joinables;
using Rdmp.Core.QueryBuilding;
using Rdmp.Core.ReusableLibraryCode.Checks;
using RdmpCohortScript;
using Tests.Common;

namespace HICPluginTests;

/// <summary>
/// Builds cohorts on fake patient data, exports each as a build script, rebuilds it, and runs RDMP's own query
/// for the original and the rebuilt cohort. The two must return the same patients. The plugin writes no SQL;
/// the SQL here comes from RDMP's <see cref="CohortQueryBuilder"/>.
/// </summary>
public class CohortScriptPatientTests : DatabaseTests
{
    [Test]
    public void RebuiltCohortReturnsTheSamePatientsAsTheOriginalForSetsUnderExcept()
    {
        var db = GetCleanedServer(DatabaseType.MicrosoftSQLServer);

        var admissions = Table("cs_admissions", new[] { "chi", "code" },
            Rows(1, 8, i => new object[] { P(i), "E11" }).Concat(new[] { new object[] { P(9), "I10" } }));
        var prescribing = Table("cs_prescribing", new[] { "chi", "drug" },
            new[] { 2, 4, 6, 8, 10 }.Select(i => new object[] { P(i), "Diazepam" }));
        var demography = Table("cs_demography", new[] { "chi", "date_of_death" },
            Rows(1, 12, i => new object[] { P(i), i is 2 or 4 or 9 ? "2021-01-01" : null }));

        var cic = new CohortIdentificationConfiguration(CatalogueRepository, "Patient check, except");
        cic.CreateRootContainerIfNotExists();
        var root = cic.RootCohortAggregateContainer;
        root.Operation = SetOperation.EXCEPT;
        root.SaveToDatabase();

        var inclusion = new CohortAggregateContainer(CatalogueRepository, SetOperation.INTERSECT) { Name = "Inclusion" };
        inclusion.SaveToDatabase();
        root.AddChild(inclusion);
        var exclusion = new CohortAggregateContainer(CatalogueRepository, SetOperation.UNION) { Name = "Exclusion", Order = 1 };
        exclusion.SaveToDatabase();
        root.AddChild(exclusion);

        var setA = AddSet(cic, inclusion, Import(db, admissions), 0);
        var codeFilter = AddFilter(setA, "Diabetes code", "code LIKE @code");
        var codeParam = codeFilter.GetFilterFactory().CreateNewParameter(codeFilter, "DECLARE @code AS varchar(10)");
        codeParam.Value = "'E1%'";
        codeParam.SaveToDatabase();

        var setB = AddSet(cic, inclusion, Import(db, prescribing), 1);
        AddFilter(setB, "Diazepam", "drug = 'Diazepam'");

        var setC = AddSet(cic, exclusion, Import(db, demography), 0);
        AddFilter(setC, "Has died", "date_of_death IS NOT NULL");

        // diabetic (1-8) and on diazepam (2,4,6,8,10), minus the dead (2,4,9)
        AssertRebuildReturnsSamePatients(db, cic, new[] { P(6), P(8) });
    }

    [Test]
    public void RebuiltCohortReturnsTheSamePatientsAsTheOriginalForAPatientIndexTableAndADisabledFilter()
    {
        var db = GetCleanedServer(DatabaseType.MicrosoftSQLServer);

        var admissions = Table("cs_pit_admissions", new[] { "chi", "admission_date" },
            Rows(1, 4, i => new object[] { P(i), "2020-01-01" }));
        var prescribing = Table("cs_pit_prescribing", new[] { "chi", "drug", "prescribed_date" }, new[]
        {
            new object[] { P(1), "A", "2019-06-01" }, // before the admission
            new object[] { P(2), "A", "2020-06-01" },
            new object[] { P(3), "B", "2020-06-01" }, // drug B only counts if the disabled filter comes back
            new object[] { P(5), "A", "2020-06-01" }  // no admission
        });

        var cic = new CohortIdentificationConfiguration(CatalogueRepository, "Patient check, index table");
        cic.CreateRootContainerIfNotExists();
        var root = cic.RootCohortAggregateContainer;
        root.Operation = SetOperation.UNION;
        root.SaveToDatabase();

        var admissionsCata = Import(db, admissions);
        // no count column: RDMP's default count(*) has no alias, so the joined table would have an unnamed column
        var pit = new AggregateConfiguration(CatalogueRepository, admissionsCata, "Admissions") { CountSQL = null };
        pit.SaveToDatabase();
        foreach (var ei in admissionsCata.GetAllExtractionInformation(ExtractionCategory.Any)
                     .Where(e => e.GetRuntimeName() is "chi" or "admission_date"))
            _ = new AggregateDimension(CatalogueRepository, ei, pit);
        cic.EnsureNamingConvention(pit);
        var joinable = new JoinableCohortAggregateConfiguration(CatalogueRepository, cic, pit);

        var set = AddSet(cic, root, Import(db, prescribing), 0);
        var use = joinable.AddUser(set);
        use.JoinType = ExtractionJoinType.Inner;
        use.SaveToDatabase();

        var rootFc = (AggregateFilterContainer)set.RootFilterContainer;
        _ = AddFilter(set, "After an admission", $"prescribed_date >= ix{joinable.ID}.admission_date");
        var or = new AggregateFilterContainer(CatalogueRepository, FilterContainerOperation.OR);
        rootFc.AddChild(or);
        new AggregateFilter(CatalogueRepository, "Drug A", or) { WhereSQL = "drug = 'A'" }.SaveToDatabase();
        new AggregateFilter(CatalogueRepository, "Drug B", or) { WhereSQL = "drug = 'B'", IsDisabled = true }
            .SaveToDatabase();

        // prescribed after an admission (2, 3), and drug A only, because the drug B filter is disabled
        AssertRebuildReturnsSamePatients(db, cic, new[] { P(2) });
    }

    [Test]
    public void RebuiltCohortReturnsTheSamePatientsAsTheOriginalForAPrescriptionWindowAfterAnAdmission()
    {
        var db = GetCleanedServer(DatabaseType.MicrosoftSQLServer);

        var admissions = Table("cs_cx_admissions", new[] { "chi", "admission_date" },
            Rows(1, 6, i => new object[] { P(i), "2020-01-01" }));
        var prescribing = Table("cs_cx_prescribing", new[] { "chi", "drug", "prescribed_date" }, new[]
        {
            new object[] { P(1), "A", "2019-12-01" }, // before the admission
            new object[] { P(2), "A", "2020-02-01" }, // inside the 90-day window
            new object[] { P(3), "A", "2020-06-01" }, // beyond the window; inside it if @window grew
            new object[] { P(4), "A", "2020-03-01" }, // inside, but the diagnosis set rejects them
            new object[] { P(5), "B", "2020-02-01" }, // inside, but drug B's filter is disabled
            new object[] { P(6), "A", "2020-01-15" }, // inside
            new object[] { P(7), "A", "2020-02-01" }  // no admission
        });
        var diagnoses = Table("cs_cx_diagnoses", new[] { "chi", "code", "diagnosis_date" }, new[]
        {
            new object[] { P(2), "E11.2", "2018-05-01" },
            new object[] { P(3), "E11.2", "2018-05-01" },
            new object[] { P(4), "I10", "2018-05-01" },   // not diabetes
            new object[] { P(5), "E11.2", "2018-05-01" },
            new object[] { P(6), "E11.9", "2010-05-01" }  // too early, but kept by the code branch of the OR
        });

        var cic = new CohortIdentificationConfiguration(CatalogueRepository, "Patient check, prescription window");
        cic.CreateRootContainerIfNotExists();
        var root = cic.RootCohortAggregateContainer;
        root.Operation = SetOperation.INTERSECT;
        root.SaveToDatabase();

        var admissionsCata = Import(db, admissions);
        var pit = new AggregateConfiguration(CatalogueRepository, admissionsCata, "Admissions") { CountSQL = null };
        pit.SaveToDatabase();
        foreach (var ei in admissionsCata.GetAllExtractionInformation(ExtractionCategory.Any)
                     .Where(e => e.GetRuntimeName() is "chi" or "admission_date"))
            _ = new AggregateDimension(CatalogueRepository, ei, pit);
        cic.EnsureNamingConvention(pit);
        var joinable = new JoinableCohortAggregateConfiguration(CatalogueRepository, cic, pit);

        // prescribed drug A within @window days of an admission
        var prescribed = AddSet(cic, root, Import(db, prescribing), 0);
        var use = joinable.AddUser(prescribed);
        use.JoinType = ExtractionJoinType.Inner;
        use.SaveToDatabase();
        new AnyTableSqlParameter(CatalogueRepository, prescribed, "DECLARE @window AS int") { Value = "90" }
            .SaveToDatabase();
        AddFilter(prescribed, "Within the window",
            $"prescribed_date BETWEEN ix{joinable.ID}.admission_date AND DATEADD(day, @window, ix{joinable.ID}.admission_date)");
        var drugs = new AggregateFilterContainer(CatalogueRepository, FilterContainerOperation.OR);
        ((AggregateFilterContainer)prescribed.RootFilterContainer).AddChild(drugs);
        new AggregateFilter(CatalogueRepository, "Drug A", drugs) { WhereSQL = "drug = 'A'" }.SaveToDatabase();
        new AggregateFilter(CatalogueRepository, "Drug B", drugs) { WhereSQL = "drug = 'B'", IsDisabled = true }
            .SaveToDatabase();

        // diabetes, diagnosed since 2015 or with code E11.9
        var diagnosed = AddSet(cic, root, Import(db, diagnoses), 1);
        AddFilter(diagnosed, "Diabetes", "code LIKE 'E11%'");
        var since = new AggregateFilterContainer(CatalogueRepository, FilterContainerOperation.OR);
        ((AggregateFilterContainer)diagnosed.RootFilterContainer).AddChild(since);
        new AggregateFilter(CatalogueRepository, "Since 2015", since) { WhereSQL = "diagnosis_date >= '2015-01-01'" }
            .SaveToDatabase();
        new AggregateFilter(CatalogueRepository, "Code E11.9", since) { WhereSQL = "code = 'E11.9'" }.SaveToDatabase();

        // prescribed in the window (2, 4, 6) and diagnosed (2, 3, 5, 6)
        AssertRebuildReturnsSamePatients(db, cic, new[] { P(2), P(6) });
    }

    [Test]
    public void RebuiltCohortKeepsTheCountColumnsThatChangeWhatExceptCompares()
    {
        var db = GetCleanedServer(DatabaseType.MicrosoftSQLServer);

        // with a count column each set returns (patient, count), so EXCEPT removes a patient only when both match
        var visits = Table("cs_count_visits", new[] { "chi" },
            new[] { P(1), P(1), P(2) }.Select(p => new object[] { p }));
        var calls = Table("cs_count_calls", new[] { "chi" },
            new[] { P(1), P(2) }.Select(p => new object[] { p }));

        var cic = new CohortIdentificationConfiguration(CatalogueRepository, "Patient check, count columns");
        cic.CreateRootContainerIfNotExists();
        var root = cic.RootCohortAggregateContainer;
        root.Operation = SetOperation.EXCEPT;
        root.SaveToDatabase();

        foreach (var (table, order) in new[] { (visits, 0), (calls, 1) })
        {
            var set = AddSet(cic, root, Import(db, table), order);
            set.CountSQL = "count(*)";
            set.SaveToDatabase();
        }

        // P01 has 2 visits and 1 call, so (P01, 2) is not removed; P02 has 1 of each and is removed
        AssertRebuildReturnsSamePatients(db, cic, new[] { P(1) });
    }

    // the original, its rebuild from the exported script, and the same script typed line by line must all agree
    [TestCase(false, TestName = "AMandatoryFilterChangedAfterTheExportDoesNotChangeTheRebuild(set)")]
    [TestCase(true, TestName = "AMandatoryFilterChangedAfterTheExportDoesNotChangeTheRebuild(patient index table)")]
    public void AMandatoryFilterChangedAfterTheExportDoesNotChangeTheRebuild(bool onPatientIndexTable)
    {
        var db = GetCleanedServer(DatabaseType.MicrosoftSQLServer);
        var people = Import(db, Table($"cs_mand_people_{onPatientIndexTable}", new[] { "chi", "age" },
            new[] { (1, 19), (2, 25), (3, 16), (4, 30) }.Select(p => new object[] { P(p.Item1), p.Item2 })));
        var age = people.GetAllExtractionInformation(ExtractionCategory.Any).Single(e => e.GetRuntimeName() == "age");
        var mandatory = new ExtractionFilter(CatalogueRepository, "Adults", age) { WhereSQL = "age >= 18", IsMandatory = true };
        mandatory.SaveToDatabase();

        var cic = new CohortIdentificationConfiguration(CatalogueRepository, $"Patient check, mandatory {onPatientIndexTable}");
        cic.CreateRootContainerIfNotExists();
        var activator = new ConsoleInputManager(RepositoryLocator, ThrowImmediatelyCheckNotifier.Quiet) { DisallowInput = true };

        if (!onPatientIndexTable)
        {
            // the set copies today's mandatory filter, as a person adding the catalogue would get it
            var added = CommandLine.Run(activator, "AddCatalogueToCohortSet", $"CohortAggregateContainer:{cic.RootCohortAggregateContainer_ID}",
                $"Catalogue:{people.ID}", "null", "null", "true");
            Assert.That(added.Completed, Is.True, added.ImpossibleReason);
        }
        else
        {
            var made = CommandLine.Run(activator, "AddPatientIndexTable", $"CohortIdentificationConfiguration:{cic.ID}",
                $"Catalogue:{people.ID}", "null", "null", "null", "true");
            Assert.That(made.Completed, Is.True, made.ImpossibleReason);
            var visits = Import(db, Table("cs_mand_visits", new[] { "chi" }, Rows(1, 4, i => new object[] { P(i) })));
            var set = AddSet(cic, cic.RootCohortAggregateContainer, visits, 0);
            var use = cic.GetAllJoinables().Single().AddUser(set);
            use.JoinType = ExtractionJoinType.Inner;
            use.SaveToDatabase();
        }

        // adults (19, 25, 30); a rebuild that copied today's filter as well would drop the 19-year-old
        AssertRebuildReturnsSamePatients(db, cic, new[] { P(1), P(2), P(4) }, () =>
        {
            mandatory.WhereSQL = "age >= 21";
            mandatory.SaveToDatabase();
        });
    }

    [Test]
    public void ASetUsingTheSecondOfTwoIdentifierColumnsReturnsTheSamePatients()
    {
        var db = GetCleanedServer(DatabaseType.MicrosoftSQLServer);
        var births = Import(db, Table("cs_two_ids", new[] { "chi", "mother_chi" },
            new[] { new object[] { "C1", "M1" }, new object[] { "C2", "M1" }, new object[] { "C3", "M2" } }));
        var mother = births.GetAllExtractionInformation(ExtractionCategory.Any).Single(e => e.GetRuntimeName() == "mother_chi");
        mother.IsExtractionIdentifier = true;
        mother.SaveToDatabase();

        var cic = new CohortIdentificationConfiguration(CatalogueRepository, "Patient check, second identifier");
        cic.CreateRootContainerIfNotExists();
        var activator = new ConsoleInputManager(RepositoryLocator, ThrowImmediatelyCheckNotifier.Quiet) { DisallowInput = true };
        var added = CommandLine.Run(activator, "AddCatalogueToCohortSet", $"CohortAggregateContainer:{cic.RootCohortAggregateContainer_ID}",
            $"Catalogue:{births.ID}", "null", "mother_chi", "false");
        Assert.That(added.Completed, Is.True, added.ImpossibleReason);

        AssertRebuildReturnsSamePatients(db, cic, new[] { "M1", "M2" });
    }

    [Test]
    public void APatientIndexTableWithTwoComputedColumnsReturnsTheSamePatients()
    {
        var db = GetCleanedServer(DatabaseType.MicrosoftSQLServer);
        var stays = Import(db, Table("cs_stays", new[] { "chi", "admission_date", "discharge_date" }, new[]
        {
            new object[] { P(1), "2020-01-01", "2020-01-10" },
            new object[] { P(1), "2020-03-01", "2020-03-05" },
            new object[] { P(2), "2020-02-01", "2020-02-03" }
        }));
        var prescribing = Import(db, Table("cs_stays_prescribing", new[] { "chi", "prescribed_date" }, new[]
        {
            new object[] { P(1), "2020-02-15" }, // between the first admission and the last discharge
            new object[] { P(2), "2020-02-10" }, // after the last discharge
            new object[] { P(3), "2020-02-15" }  // no stays
        }));

        var cic = new CohortIdentificationConfiguration(CatalogueRepository, "Patient check, computed columns");
        cic.CreateRootContainerIfNotExists();
        var pit = new AggregateConfiguration(CatalogueRepository, stays, "Stays") { CountSQL = "count(*) AS stays" };
        pit.SaveToDatabase();
        var columns = stays.GetAllExtractionInformation(ExtractionCategory.Any);
        _ = new AggregateDimension(CatalogueRepository, columns.Single(e => e.GetRuntimeName() == "chi"), pit);
        foreach (var (column, function, alias) in new[] { ("admission_date", "MIN", "first_in"), ("discharge_date", "MAX", "last_out") })
        {
            var ei = columns.Single(e => e.GetRuntimeName() == column);
            new AggregateDimension(CatalogueRepository, ei, pit) { SelectSQL = $"{function}({ei.SelectSQL})", Alias = alias, GroupBy = false }
                .SaveToDatabase();
        }

        cic.EnsureNamingConvention(pit);
        var joinable = new JoinableCohortAggregateConfiguration(CatalogueRepository, cic, pit);
        var set = AddSet(cic, cic.RootCohortAggregateContainer, prescribing, 0);
        var use = joinable.AddUser(set);
        use.JoinType = ExtractionJoinType.Inner;
        use.SaveToDatabase();
        // the filter also uses the count column, so a rebuilt table without it would not run
        AddFilter(set, "Between stays",
            $"prescribed_date BETWEEN ix{joinable.ID}.first_in AND ix{joinable.ID}.last_out AND ix{joinable.ID}.stays >= 2");

        // P01 has two stays and a prescription between them; P02 has one stay
        AssertRebuildReturnsSamePatients(db, cic, new[] { P(1) });
    }

    [Test]
    public void AFilterUsingItsPatientIndexTablesParameterReturnsTheSamePatients()
    {
        var db = GetCleanedServer(DatabaseType.MicrosoftSQLServer);
        var admissions = Import(db, Table("cs_pit_parameter_admissions", new[] { "chi", "admission_date" }, new[]
        {
            new object[] { P(1), "2019-01-01" }, // before @since, so not in the patient index table
            new object[] { P(2), "2021-01-01" }
        }));
        var prescribing = Import(db, Table("cs_pit_parameter_prescribing", new[] { "chi", "prescribed_date" }, new[]
        {
            new object[] { P(1), "2021-06-01" },
            new object[] { P(2), "2021-06-01" }
        }));

        var cic = new CohortIdentificationConfiguration(CatalogueRepository, "Patient check, parameter of a patient index table");
        cic.CreateRootContainerIfNotExists();
        var pit = new AggregateConfiguration(CatalogueRepository, admissions, "Admissions") { CountSQL = null };
        pit.SaveToDatabase();
        foreach (var ei in admissions.GetAllExtractionInformation(ExtractionCategory.Any)
                     .Where(e => e.GetRuntimeName() is "chi" or "admission_date"))
            _ = new AggregateDimension(CatalogueRepository, ei, pit);
        cic.EnsureNamingConvention(pit);
        var joinable = new JoinableCohortAggregateConfiguration(CatalogueRepository, cic, pit);
        new AnyTableSqlParameter(CatalogueRepository, pit, "DECLARE @since AS date") { Value = "'2020-01-01'" }.SaveToDatabase();
        var pitFilters = new AggregateFilterContainer(CatalogueRepository, FilterContainerOperation.AND);
        pit.RootFilterContainer_ID = pitFilters.ID;
        pit.SaveToDatabase();
        new AggregateFilter(CatalogueRepository, "Recent admissions", pitFilters) { WhereSQL = "admission_date >= @since" }.SaveToDatabase();

        // the set's filter uses @since, which RDMP declares once for the set and the table it joins
        var set = AddSet(cic, cic.RootCohortAggregateContainer, prescribing, 0);
        var use = joinable.AddUser(set);
        use.JoinType = ExtractionJoinType.Inner;
        use.SaveToDatabase();
        AddFilter(set, "Prescribed after a recent admission",
            $"prescribed_date >= @since AND prescribed_date >= ix{joinable.ID}.admission_date");

        AssertRebuildReturnsSamePatients(db, cic, new[] { P(2) });
    }

    [Test]
    public void TwoFiltersSharingOneFiltersParameterReturnTheSamePatients()
    {
        var db = GetCleanedServer(DatabaseType.MicrosoftSQLServer);
        var prescribing = Import(db, Table("cs_shared_parameter", new[] { "chi", "drug" }, new[]
        {
            new object[] { P(1), "A" },
            new object[] { P(2), "B" }
        }));

        var cic = new CohortIdentificationConfiguration(CatalogueRepository, "Patient check, parameter shared by two filters");
        cic.CreateRootContainerIfNotExists();
        var set = AddSet(cic, cic.RootCohortAggregateContainer, prescribing, 0);

        // @drug is declared on the second filter only. RDMP declares the parameters of all of a set's filters in
        // one query, so the first filter may use it too.
        AddFilter(set, "Uses the drug", "drug = @drug");
        var declaring = AddFilter(set, "Declares the drug", "chi IS NOT NULL OR drug = @drug");
        var drug = (AggregateFilterParameter)declaring.GetFilterFactory().CreateNewParameter(declaring, "DECLARE @drug AS varchar(5)");
        drug.Value = "'A'";
        drug.SaveToDatabase();

        AssertRebuildReturnsSamePatients(db, cic, new[] { P(1) });
    }

    // A set that the build did not make can have a name that starts with the new cohort's prefix, cic_<id>_. The
    // clean-up after a failed build removes what the build made, and must leave that set alone.
    [TestCase("AddCatalogueToCohortSet", TestName = "OnSqlServerAFailedSetLineLeavesAnOlderSetThatOnlySharesTheNewCohortsPrefix")]
    [TestCase("AddPatientIndexTable", TestName = "OnSqlServerAFailedPatientIndexTableLineLeavesAnOlderSetThatOnlySharesTheNewCohortsPrefix")]
    [TestCase("SetTopX", TestName = "OnSqlServerAFailedLaterLineLeavesAnOlderSetThatOnlySharesTheNewCohortsPrefix")]
    public void OnSqlServerAFailedBuildLeavesAnOlderSetThatOnlySharesTheNewCohortsPrefix(string failingLine)
    {
        var db = GetCleanedServer(DatabaseType.MicrosoftSQLServer);
        var catalogue = Import(db, Table("cs_cleanup", new[] { "chi" }, Rows(1, 2, i => new object[] { P(i) })));
        var chi = catalogue.GetAllExtractionInformation(ExtractionCategory.Any).Single();

        // SQL Server gives each cohort the id after the last one it gave, also when that cohort is deleted
        var probe = new CohortIdentificationConfiguration(CatalogueRepository, $"Id probe {Guid.NewGuid():N}");
        var cohortId = probe.ID + 1;
        probe.DeleteInDatabase();

        var failsOnItsFirstName = failingLine != "SetTopX";
        if (failsOnItsFirstName)
        {
            // "People in <catalogue>" fits, but the older set has that name, and the copy number does not fit
            catalogue.Name = new string('c', 500 - $"cic_{cohortId}_People in  (Copy 1)".Length + 1);
            catalogue.SaveToDatabase();
        }

        var older = new AggregateConfiguration(CatalogueRepository, catalogue,
            failsOnItsFirstName ? $"cic_{cohortId}_People in {catalogue.Name}" : $"cic_{cohortId}_Independent");
        var column = new AggregateDimension(CatalogueRepository, chi, older);

        (int[] Cohorts, int[] Containers, int[] Sets, int[] Columns, int[] Tables) Ids() => (
            CatalogueRepository.GetAllObjects<CohortIdentificationConfiguration>().Select(o => o.ID).OrderBy(i => i).ToArray(),
            CatalogueRepository.GetAllObjects<CohortAggregateContainer>().Select(o => o.ID).OrderBy(i => i).ToArray(),
            CatalogueRepository.GetAllObjects<AggregateConfiguration>().Select(o => o.ID).OrderBy(i => i).ToArray(),
            CatalogueRepository.GetAllObjects<AggregateDimension>().Select(o => o.ID).OrderBy(i => i).ToArray(),
            CatalogueRepository.GetAllObjects<JoinableCohortAggregateConfiguration>().Select(o => o.ID).OrderBy(i => i).ToArray());
        var before = Ids();

        var create = "CreateNewCohortIdentificationConfiguration \"Cleanup check\" => $cic1 $c1 $c2 $c3";
        var set = $"AddCatalogueToCohortSet CohortAggregateContainer:$c2 Catalogue:{catalogue.ID} \"{catalogue.Name}\" \"chi\" false => $a1 $a1.chi";
        var lines = failingLine switch
        {
            "AddCatalogueToCohortSet" => new[] { create, set },
            "AddPatientIndexTable" => new[]
            {
                create,
                $"AddPatientIndexTable CohortIdentificationConfiguration:$cic1 Catalogue:{catalogue.ID} \"{catalogue.Name}\" \"chi\" null false => $a1 $j1 $a1.chi"
            },
            _ => new[] { create, set, "SetTopX AggregateConfiguration:$a1 0 null Descending" }
        };
        var script = new FileInfo(Path.Join(Path.GetTempPath(), $"rdmp-cohortscript-{Guid.NewGuid()}.yaml"));
        File.WriteAllText(script.FullName, "cohort-script-format: \"1\"\nCommands:\n" + string.Concat(lines.Select(l => $"  - {YamlText.DoubleQuoted(l)}\n")));
        try
        {
            var activator = new ConsoleInputManager(RepositoryLocator, ThrowImmediatelyCheckNotifier.Quiet) { DisallowInput = true };
            var failure = Assert.Throws<CohortScriptRebuildException>(() =>
                new ExecuteCommandBuildCohortFromScript(activator, script, $"Cleanup check {Guid.NewGuid():N}").Execute());

            Assert.Multiple(() =>
            {
                Assert.That(failure.Cleanup?.Cohort?.ID, Is.EqualTo(cohortId),
                    "The fixture should give the older set the prefix of the cohort the build made.");
                Assert.That(failure.CommandRefusal, Is.EqualTo(failsOnItsFirstName ? CohortScriptRefusal.SetNameTooLong : CohortScriptRefusal.BadRowCount));
                Assert.That(CatalogueRepository.GetAllObjectsInIDList<AggregateConfiguration>(new[] { older.ID }).Select(a => a.Name),
                    Is.EqualTo(new[] { older.Name }), "The older set should still be there, with its name.");
                Assert.That(CatalogueRepository.GetAllObjectsWhere<AggregateDimension>("AggregateConfiguration_ID", older.ID).Select(d => d.ID),
                    Is.EqualTo(new[] { column.ID }), "The older set should still have its column.");
                Assert.That(Ids(), Is.EqualTo(before), "Nothing of the failed build should be left, and nothing else should be gone.");
                Assert.That(failure.Cleanup?.Incomplete, Is.False);
            });
        }
        finally
        {
            script.Delete();
        }
    }

    // RDMP lets a person give two sets one name. The script gives the second "(Copy 1)", and the name of a set does
    // not change which patients it returns.
    [Test]
    public void ACohortWithTwoSetsOfOneNameReturnsTheSamePatientsAfterARebuild()
    {
        var db = GetCleanedServer(DatabaseType.MicrosoftSQLServer);

        var admissions = Table("cs_admissions", new[] { "chi", "code" }, Rows(1, 8, i => new object[] { P(i), "E11" }));
        var prescribing = Table("cs_prescribing", new[] { "chi", "drug" },
            new[] { 2, 4, 6, 8, 10 }.Select(i => new object[] { P(i), "Diazepam" }));

        var cic = new CohortIdentificationConfiguration(CatalogueRepository, "Patient check, one name twice");
        cic.CreateRootContainerIfNotExists();
        var root = cic.RootCohortAggregateContainer;
        root.Operation = SetOperation.INTERSECT;
        root.SaveToDatabase();

        var first = AddSet(cic, root, Import(db, admissions), 0);
        var second = AddSet(cic, root, Import(db, prescribing), 1);
        second.Name = first.Name;
        second.SaveToDatabase();

        // admitted (1-8) and on diazepam (2,4,6,8,10)
        AssertRebuildReturnsSamePatients(db, cic, new[] { P(2), P(4), P(6), P(8) });

        var rebuilt = CatalogueRepository.GetAllObjectsWhere<CohortIdentificationConfiguration>("Name", $"{cic.Name} (rebuilt)").Single();
        var shortName = first.Name[$"cic_{cic.ID}_".Length..];
        Assert.That(rebuilt.RootCohortAggregateContainer.GetAllAggregateConfigurationsRecursively().Select(s => s.Name),
            Is.EquivalentTo(new[] { $"cic_{rebuilt.ID}_{shortName}", $"cic_{rebuilt.ID}_{shortName} (Copy 1)" }),
            "The rebuilt cohort should have the first name once and the copy name once.");
    }

    private void AssertRebuildReturnsSamePatients(DiscoveredDatabase db, CohortIdentificationConfiguration original,
        string[] expected, Action betweenExportAndRebuild = null)
    {
        var activator = new ConsoleInputManager(RepositoryLocator, ThrowImmediatelyCheckNotifier.Quiet)
        {
            DisallowInput = true
        };

        var outDir = new DirectoryInfo(Path.Join(Path.GetTempPath(), $"rdmp-cohortscript-{Guid.NewGuid()}"));
        try
        {
            new ExecuteCommandExportCohortAsScript(activator, original, outDir).Execute();
            var script = new FileInfo(Path.Join(outDir.FullName, original.Name, "build.script.yaml"));
            var originalPatients = Patients(db, original);
            betweenExportAndRebuild?.Invoke();

            var rebuiltName = $"{original.Name} (rebuilt)";
            new ExecuteCommandBuildCohortFromScript(activator, script, rebuiltName).Execute();
            var rebuilt = CatalogueRepository
                .GetAllObjectsWhere<CohortIdentificationConfiguration>("Name", rebuiltName).Single();
            var typed = TypedScript.Run(activator, File.ReadAllText(script.FullName), $"{original.Name} (typed)");

            Assert.Multiple(() =>
            {
                Assert.That(originalPatients, Is.EquivalentTo(expected),
                    "The original cohort should return the patients the fake data was built for.");
                Assert.That(Patients(db, rebuilt), Is.EquivalentTo(originalPatients),
                    $"The rebuilt cohort should return the same patients as the original. Script:{Environment.NewLine}{File.ReadAllText(script.FullName)}");
                Assert.That(Patients(db, typed), Is.EquivalentTo(originalPatients),
                    "The script typed line by line should give the same patients as the original.");
            });
        }
        finally
        {
            if (outDir.Exists) outDir.Delete(true);
        }
    }

    private static string[] Patients(DiscoveredDatabase db, CohortIdentificationConfiguration cic)
    {
        var sql = new CohortQueryBuilder(cic, null).SQL;
        var patients = new List<string>();
        using var con = db.Server.GetConnection();
        con.Open();
        using var cmd = db.Server.GetCommand(sql, con);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            patients.Add(Convert.ToString(reader[0]));
        return patients.OrderBy(p => p).ToArray();
    }

    private AggregateConfiguration AddSet(CohortIdentificationConfiguration cic, CohortAggregateContainer container,
        ICatalogue cata, int order)
    {
        var set = new AggregateConfiguration(CatalogueRepository, cata, cata.Name);
        var chi = cata.GetAllExtractionInformation(ExtractionCategory.Any)
            .Single(e => e.GetRuntimeName().Equals("chi", StringComparison.OrdinalIgnoreCase));
        _ = new AggregateDimension(CatalogueRepository, chi, set);
        cic.EnsureNamingConvention(set);
        container.AddChild(set, order);

        var fc = new AggregateFilterContainer(CatalogueRepository, FilterContainerOperation.AND);
        set.RootFilterContainer_ID = fc.ID;
        set.SaveToDatabase();
        return set;
    }

    private AggregateFilter AddFilter(AggregateConfiguration set, string name, string whereSql)
    {
        var filter = new AggregateFilter(CatalogueRepository, name, (AggregateFilterContainer)set.RootFilterContainer)
        {
            WhereSQL = whereSql
        };
        filter.SaveToDatabase();
        return filter;
    }

    private ICatalogue Import(DiscoveredDatabase db, DataTable data)
    {
        var cata = Import(db.CreateTable(data.TableName, data));
        var chi = cata.GetAllExtractionInformation(ExtractionCategory.Any)
            .Single(e => e.GetRuntimeName().Equals("chi", StringComparison.OrdinalIgnoreCase));
        chi.IsExtractionIdentifier = true;
        chi.SaveToDatabase();
        return cata;
    }

    private static DataTable Table(string name, string[] columns, IEnumerable<object[]> rows)
    {
        var dt = new DataTable(name);
        foreach (var c in columns) dt.Columns.Add(c);
        foreach (var r in rows) dt.Rows.Add(r.Select(v => v ?? DBNull.Value).ToArray());
        return dt;
    }

    private static IEnumerable<object[]> Rows(int from, int to, Func<int, object[]> row) =>
        Enumerable.Range(from, to - from + 1).Select(row);

    private static string P(int i) => $"P{i:00}";
}
