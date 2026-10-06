using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Threading;
using AB.LinkManager.Addin.Infrastructure;

namespace AB.LinkManager.Addin.Acc
{
    /// <summary>
    /// The OAuth access token of the user signed in to Autodesk inside Revit.
    ///
    /// Revit keeps the sign-in session in SSONET.dll, which ships in the Revit program folder; its
    /// AdWebServicesBase singleton hands out the current token. Using it means: same user, same ACC
    /// permissions, no app registration and no stored credentials - if you can open a cloud model in
    /// Revit, you can browse and link it here.
    ///
    /// This is an UNDOCUMENTED internal Revit component, so every step is checked and any failure
    /// comes back as a readable message instead of an exception. A future Revit may change it.
    ///
    /// THREADING - the token is always read on Revit's main thread. Asked from a worker thread (the
    /// ACC client continues on worker threads after each web request), the call is handed to the main
    /// thread. Verified the hard way in Revit 2026.5: reading it from a worker thread while the main
    /// thread waited for that worker froze Revit. The token is also reused for two minutes (Autodesk
    /// tokens live about an hour), so parallel folder reads do not queue up on the main thread.
    ///
    /// Technique first published by ForgeExplorer (github.com/leyarx/ForgeExplorer, MIT) and packaged
    /// for batch linking by Zhequan Zhang in BIM Link Manager.
    /// </summary>
    internal static class AutodeskSession
    {
        private const string TypeName = "Autodesk.Revit.AdWebServicesBase";
        private const BindingFlags AnyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        private const BindingFlags AnyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        private static readonly object Gate = new object();
        private static MethodInfo _getInstance;
        private static MethodInfo _getToken;
        private static string _setupProblem;

        private static readonly TimeSpan Reuse = TimeSpan.FromMinutes(2);
        private static Dispatcher _main;
        private static string _token;
        private static DateTime _tokenTime;

        /// <summary>Call once on Revit's main thread (App.OnStartup).</summary>
        public static void Initialize() => _main = Dispatcher.CurrentDispatcher;

        /// <summary>
        /// The current access token, from any thread. Throws InvalidOperationException with a
        /// user-readable message.
        /// </summary>
        public static string GetAccessToken()
        {
            lock (Gate)
            {
                if (_token != null && DateTime.UtcNow - _tokenTime < Reuse) return _token;
            }

            string token = _main == null || _main.CheckAccess()
                ? ReadToken()
                : _main.Invoke(new Func<string>(ReadToken));

            lock (Gate)
            {
                _token = token;
                _tokenTime = DateTime.UtcNow;
            }
            return token;
        }

        /// <summary>Forget the reused token - e.g. after ACC refused it.</summary>
        public static void Forget()
        {
            lock (Gate) _token = null;
        }

        private static string ReadToken()
        {
            if (!EnsureMethods()) throw new InvalidOperationException(_setupProblem);

            object service;
            try { service = _getInstance.Invoke(null, null); }
            catch (Exception ex) { throw Fail("Revit's sign-in service did not start: " + Inner(ex).Message, ex); }
            if (service == null) throw new InvalidOperationException(NotSignedIn);

            string token;
            try { token = _getToken.Invoke(service, null) as string; }
            catch (Exception ex) { throw Fail("Revit could not provide the Autodesk sign-in: " + Inner(ex).Message, ex); }

            if (string.IsNullOrWhiteSpace(token)) throw new InvalidOperationException(NotSignedIn);
            return token;
        }

        private const string NotSignedIn =
            "You are not signed in to Autodesk. Sign in from the top right corner of Revit, then try again.";

        /// <summary>Finds the two methods once per Revit session.</summary>
        private static bool EnsureMethods()
        {
            lock (Gate)
            {
                if (_getToken != null) return true;
                if (_setupProblem != null) return false;

                string folder = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty);
                string dll = Path.Combine(folder ?? string.Empty, "SSONET.dll");
                if (!File.Exists(dll))
                    return SetupFailed("Revit's sign-in component (SSONET.dll) was not found in " + folder + ".");

                Type type;
                try { type = Assembly.LoadFrom(dll).GetType(TypeName, false); }
                catch (Exception ex) { Log.Error("Loading " + dll + " failed.", ex); return SetupFailed("Revit's sign-in component could not be loaded."); }
                if (type == null)
                    return SetupFailed("This Revit version keeps the Autodesk sign-in differently (" + TypeName + " not found). Please report it.");

                _getInstance = type.GetMethod("GetInstance", AnyStatic, null, Type.EmptyTypes, null);
                MethodInfo getToken = type.GetMethod("GetOAuth2AccessToken", AnyInstance, null, Type.EmptyTypes, null);
                if (_getInstance == null || getToken == null)
                    return SetupFailed("This Revit version keeps the Autodesk sign-in differently (methods not found). Please report it.");

                _getToken = getToken;
                return true;
            }
        }

        private static bool SetupFailed(string problem)
        {
            _setupProblem = problem;
            Log.Warn(problem);
            return false;
        }

        private static InvalidOperationException Fail(string message, Exception ex)
        {
            Log.Error(message, ex);
            return new InvalidOperationException(message, ex);
        }

        private static Exception Inner(Exception ex)
        {
            while (ex.InnerException != null) ex = ex.InnerException;
            return ex;
        }
    }
}
