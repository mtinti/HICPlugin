// The rules for the name of a cohort set, in one place, so that the export, the check and the commands agree.
//
// RDMP calls a new set "People in <catalogue>" and puts cic_<cohort id>_ in front. When another set already has a
// name, RDMP adds " (Copy 1)" at the end, then " (Copy 2)", until no other set has the name
// (CohortIdentificationConfiguration.EnsureNamingConvention). RDMP's catalogue database stores at most 500
// characters for the whole name.

using System;
using System.Collections.Generic;
using System.Linq;
using Rdmp.Core.Curation.Data;
using Rdmp.Core.Curation.Data.Cohort;
using Rdmp.Core.Repositories;

namespace RdmpCohortScript;

/// <summary>RDMP's rules for the name of a cohort set: the first name, the copy number and the longest name.</summary>
internal static class CohortSetNames
{
    /// <summary>
    /// The longest name RDMP's catalogue database stores for a set (AggregateConfiguration.Name, nvarchar(500)).
    /// The cic_&lt;id&gt;_ prefix counts.
    /// </summary>
    public const int MaxLength = 500;

    /// <summary>The name RDMP gives a new set of the catalogue, before any copy number.</summary>
    public static string FirstName(ICatalogue catalogue) => $"People in {catalogue}";

    /// <summary>The name itself when it is free. Otherwise the name with the first free "(Copy n)" at its end.</summary>
    public static string Free(string name, Func<string, bool> taken)
    {
        if (!taken(name))
            return name;

        for (var copy = 1;; copy++)
        {
            var candidate = $"{name} (Copy {copy})";
            if (!taken(candidate))
                return candidate;
        }
    }

    /// <summary>
    /// The shortest prefix a cohort that is built now can get. A new cohort's id is higher than every cohort's id
    /// on the platform, so its prefix is at least this long.
    /// </summary>
    public static string ShortestNewPrefix(ICatalogueRepository repository) =>
        $"cic_{repository.GetAllObjects<CohortIdentificationConfiguration>().Select(c => c.ID).DefaultIfEmpty(0).Max() + 1}_";
}

/// <summary>
/// Follows the names that the sets of one script get, line by line, as a build gives them. The check reads a script
/// with it, and the export feeds it the lines it writes, so the export never writes a name the check refuses.
/// </summary>
internal sealed class CohortSetNameTracker
{
    // the name each set has after the lines so far, without RDMP's prefix, and the line that gave it
    private readonly Dictionary<string, (string Name, int FileLine)> _names = new(StringComparer.Ordinal);
    private readonly int _prefixLength;

    public CohortSetNameTracker(ICatalogueRepository repository)
    {
        _prefixLength = CohortSetNames.ShortestNewPrefix(repository).Length;
    }

    /// <summary>The other set that has the name now, with the line that gave it, or null when the name is free.</summary>
    public (string Set, int FileLine)? HolderOf(string set, string name)
    {
        var holder = _names.FirstOrDefault(kv => kv.Key != set && kv.Value.Name == name);
        return holder.Key == null ? null : (holder.Key, holder.Value.FileLine);
    }

    /// <summary>Records that a line asks for the name, and returns the name the set gets: with a copy number when another set has it.</summary>
    public string Give(string set, string asked, int fileLine)
    {
        var given = CohortSetNames.Free(asked, n => HolderOf(set, n) != null);
        _names[set] = (given, fileLine);
        return given;
    }

    /// <summary>Every set with the name it has after the lines so far.</summary>
    public IEnumerable<(string Set, string Name)> Names => _names.Select(kv => (kv.Key, kv.Value.Name));

    /// <summary>The fewest characters the name has in a cohort that is built now, with RDMP's prefix.</summary>
    public int LengthInANewCohort(string name) => _prefixLength + name.Length;
}
