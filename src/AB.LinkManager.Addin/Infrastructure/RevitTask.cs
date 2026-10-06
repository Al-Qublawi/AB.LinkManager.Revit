using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Autodesk.Revit.UI;

namespace AB.LinkManager.Addin.Infrastructure
{
    /// <summary>
    /// Runs code in Revit's API context from a modeless window, as an awaitable Task:
    ///
    ///     int count = await RevitTask.Run(app => LinkCatalog.Read(doc).Count);
    ///
    /// A modeless window may not call the Revit API from its own event handlers - Revit only accepts
    /// API calls while it is running an add-in's command or event. RevitTask queues the work, raises
    /// one ExternalEvent, and Revit calls Execute when it is ready. The awaiting code continues on the
    /// window's thread AFTER Revit's call has finished (RunContinuationsAsynchronously), so window code
    /// never runs inside Revit's API context by accident.
    ///
    /// Rule for this add-in: windows touch the Revit API only through RevitTask.
    ///
    /// The ExternalEvent must be created in IExternalApplication.OnStartup (or a command), which is
    /// why App calls Initialize: an event created anywhere else is never serviced.
    /// </summary>
    internal sealed class RevitTask : IExternalEventHandler
    {
        private static RevitTask _instance;

        private readonly ConcurrentQueue<Action<UIApplication>> _queue = new ConcurrentQueue<Action<UIApplication>>();
        private ExternalEvent _event;

        public static void Initialize()
        {
            _instance = new RevitTask();
            _instance._event = ExternalEvent.Create(_instance);
        }

        public static void Shutdown()
        {
            _instance?._event?.Dispose();
            _instance = null;
        }

        public static Task<T> Run<T>(Func<UIApplication, T> work)
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            RevitTask instance = _instance;
            if (instance == null)
            {
                done.SetException(new InvalidOperationException("AB Link Manager did not start correctly. Restart Revit."));
                return done.Task;
            }

            instance._queue.Enqueue(app =>
            {
                try { done.SetResult(work(app)); }
                catch (Exception ex) { done.SetException(ex); }
            });

            // Accepted, or Pending when an earlier Raise is still waiting - both mean Execute will run.
            ExternalEventRequest request = instance._event.Raise();
            if (request == ExternalEventRequest.Denied || request == ExternalEventRequest.TimedOut)
            {
                Log.Warn("ExternalEvent.Raise returned " + request + ".");
            }
            return done.Task;
        }

        public static Task Run(Action<UIApplication> work) => Run<object>(app => { work(app); return null; });

        public void Execute(UIApplication app)
        {
            while (_queue.TryDequeue(out Action<UIApplication> work)) work(app);
        }

        public string GetName() => App.ProductName;
    }
}
