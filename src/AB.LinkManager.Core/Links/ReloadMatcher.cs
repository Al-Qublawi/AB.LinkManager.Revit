using System;
using System.Collections.Generic;
using System.Linq;
using AB.LinkManager.Core.Acc;

namespace AB.LinkManager.Core
{
    /// <summary>
    /// "Reload From ACC" for many links at once: pairs each link with the ACC model of the same name
    /// among the models found in a folder tree. The user reviews every pairing before anything runs.
    /// </summary>
    public static class ReloadMatcher
    {
        /// <param name="linkNames">Link names as Revit shows them (with or without ".rvt").</param>
        /// <param name="models">Candidate ACC models, typically everything below the chosen folder.</param>
        /// <returns>One match per link name, in the same order.</returns>
        public static List<ReloadMatch> Match(IEnumerable<string> linkNames, IEnumerable<AccModel> models)
        {
            ILookup<string, AccModel> byName = models
                .Where(m => m.IsCloudModel)
                .ToLookup(m => ModelNames.Normalize(m.Name), ModelNames.Comparer);

            var matches = new List<ReloadMatch>();
            foreach (string linkName in linkNames)
            {
                List<AccModel> candidates = byName[ModelNames.Normalize(linkName)].ToList();
                matches.Add(new ReloadMatch(linkName, candidates));
            }
            return matches;
        }
    }

    public sealed class ReloadMatch
    {
        public ReloadMatch(string linkName, IList<AccModel> candidates)
        {
            LinkName = linkName;
            Candidates = candidates ?? new List<AccModel>();
            // Only an unambiguous match is chosen for the user; two models of the same name in
            // different folders must be picked by hand.
            Chosen = Candidates.Count == 1 ? Candidates[0] : null;
        }

        public string LinkName { get; }
        public IList<AccModel> Candidates { get; }
        public AccModel Chosen { get; set; }

        public string Summary
        {
            get
            {
                if (Chosen != null) return Candidates.Count > 1 ? "Chosen from " + Candidates.Count + " models of this name" : "Found";
                if (Candidates.Count > 1) return Candidates.Count + " models have this name - choose one";
                return "No model of this name in the folder";
            }
        }
    }
}
