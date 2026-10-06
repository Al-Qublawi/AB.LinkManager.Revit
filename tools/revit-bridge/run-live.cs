// Loads dev build v<N> from bytes and starts DevHarness on its OWN throwaway workshared host in
// %LOCALAPPDATA%\Temp\ABLinkDev (never the open model; ACC is only read). The test runs in its own
// ExternalEvent right after this snippet returns; read the result with report.cs.
string v = "7";
string project = "AGA P3.B SSA_Test 01";
string folder = "Project Files/WIP.MODELS.R2026/03. P03/B028/B028_AR/Consumed/B028_ME";
string modelA = "PL MODEL_TEST.rvt";
string modelB = "ME MODEL_TEST.rvt";
string dev = System.IO.Path.Combine(System.Environment.GetEnvironmentVariable("LOCALAPPDATA"), @"Temp\ABLinkDev");
System.Reflection.Assembly core = null, addin = null;
foreach (var a in System.AppDomain.CurrentDomain.GetAssemblies()) { var n = a.GetName(); if (n.Version.ToString() == "2.0.0." + v) { if (n.Name == "AB.LinkManager.Core") core = a; if (n.Name == "AB.LinkManager.Addin") addin = a; } }
if (core == null) core = System.Reflection.Assembly.Load(System.IO.File.ReadAllBytes(System.IO.Path.Combine(dev, "v" + v, "AB.LinkManager.Core.dll")));
var c = core;
System.AppDomain.CurrentDomain.AssemblyResolve += (s, e) => e.Name.StartsWith("AB.LinkManager.Core, Version=2.0.0." + v) ? c : null;
if (addin == null) addin = System.Reflection.Assembly.Load(System.IO.File.ReadAllBytes(System.IO.Path.Combine(dev, "v" + v, "AB.LinkManager.Addin.dll")));
return (string)addin.GetType("AB.LinkManager.Addin.Diagnostics.DevHarness").GetMethod("Start").Invoke(null, new object[] { document.Application, project, folder, modelA, modelB });
