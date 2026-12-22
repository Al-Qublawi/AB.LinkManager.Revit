using System;
using System.Collections.Generic;
using ABAdvTools;
using Autodesk.Revit.DB;

namespace AB.LinkManager.Addin.Infrastructure
{
    /// <summary>Every Revit API difference between 2022 and 2027 this add-in meets, in one place.</summary>
    internal static class Compat
    {
        public static long IdValue(ElementId id)
        {
            if (id == null) return -1;
#if REVIT2024_OR_GREATER
            return id.Value;
#else
            return id.IntegerValue;
#endif
        }

        public static ElementId ToId(long value)
        {
#if REVIT2024_OR_GREATER
            return new ElementId(value);
#else
            return new ElementId((int)value);
#endif
        }
    }

    /// <summary>Logging through the AB Adv Tools kit: %LOCALAPPDATA%\AB Adv Tools\Logs.</summary>
    internal static class Log
    {
        public static void Info(string message) => Safe(() => AdvToolsLog.Info("[Links] " + message));
        public static void Warn(string message) => Safe(() => AdvToolsLog.Warn("[Links] " + message));

        /// <summary>A handled failure, with the full exception - its stack trace is what finds the line at fault.</summary>
        public static void Warn(string message, Exception ex) => Safe(() => AdvToolsLog.Warn("[Links] " + message + Environment.NewLine + ex));

        public static void Error(string message, Exception ex) => Safe(() =>
        {
            AdvToolsLog.Error("[Links] " + message, ex); // the kit writes type and message only
            if (ex != null) AdvToolsLog.Info("[Links] Details: " + ex);
        });

        public static string Folder
        {
            get
            {
                try { return AdvToolsLog.Directory; }
                catch { return string.Empty; }
            }
        }

        private static void Safe(Action write)
        {
            try { write(); }
            catch { /* logging must never break Revit */ }
        }
    }

    /// <summary>
    /// Keeps Revit's own dialogs out of a batch: warnings (e.g. "shared coordinates not found") are
    /// recorded and dismissed; any error rolls that one transaction back. Revit's offered "resolutions"
    /// are never accepted - they can delete elements.
    /// </summary>
    internal sealed class Failures : IFailuresPreprocessor
    {
        public List<string> Warnings { get; } = new List<string>();
        public List<string> Errors { get; } = new List<string>();

        public static Failures Attach(Transaction transaction)
        {
            var failures = new Failures();
            FailureHandlingOptions options = transaction.GetFailureHandlingOptions();
            options.SetFailuresPreprocessor(failures);
            options.SetClearAfterRollback(true);
            options.SetForcedModalHandling(false);
            transaction.SetFailureHandlingOptions(options);
            return failures;
        }

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            bool error = false;
            foreach (FailureMessageAccessor failure in accessor.GetFailureMessages())
            {
                string text;
                try { text = failure.GetDescriptionText(); }
                catch { text = "(Revit message)"; }

                if (failure.GetSeverity() == FailureSeverity.Warning)
                {
                    if (!Warnings.Contains(text)) Warnings.Add(text);
                    accessor.DeleteWarning(failure);
                }
                else
                {
                    if (!Errors.Contains(text)) Errors.Add(text);
                    error = true;
                }
            }
            return error ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
        }
    }
}
