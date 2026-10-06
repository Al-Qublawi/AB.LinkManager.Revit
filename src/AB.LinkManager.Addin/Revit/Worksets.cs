using System.Collections.Generic;
using System.Linq;
using AB.LinkManager.Core;
using Autodesk.Revit.DB;

namespace AB.LinkManager.Addin.Revit
{
    /// <summary>Finding and creating user worksets by name (case-insensitive, as Revit compares them).</summary>
    internal static class Worksets
    {
        public static Workset Find(Document doc, string name)
        {
            if (!doc.IsWorkshared || string.IsNullOrWhiteSpace(name)) return null;
            return new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset)
                .FirstOrDefault(w => WorksetNames.Comparer.Equals(w.Name, name.Trim()));
        }

        /// <summary>
        /// Creates every named workset that does not exist yet, in the caller's open transaction.
        /// Returns the names created.
        /// </summary>
        public static List<string> CreateMissing(Document doc, IEnumerable<string> names)
        {
            var created = new List<string>();
            if (!doc.IsWorkshared) return created;
            foreach (string name in names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(WorksetNames.Comparer))
            {
                if (Find(doc, name) != null) continue;
                Workset.Create(doc, name);
                created.Add(name);
            }
            return created;
        }

        /// <summary>Puts an element on a workset through its "Workset" parameter. False when Revit refuses.</summary>
        public static bool Assign(Element element, Workset workset)
        {
            Parameter p = element?.get_Parameter(BuiltInParameter.ELEM_PARTITION_PARAM);
            if (p == null || p.IsReadOnly) return false;
            if (p.AsInteger() == workset.Id.IntegerValue) return true;
            return p.Set(workset.Id.IntegerValue);
        }
    }
}
