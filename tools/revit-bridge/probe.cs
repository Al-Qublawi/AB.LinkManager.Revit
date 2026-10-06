// Read-only: loads dev build v<N> from bytes and runs DevHarness.Probe - sign-in token, ACC hubs and
// projects, Revit's cloud regions. Changes nothing anywhere.
string v = "1";
string dev = System.IO.Path.Combine(System.Environment.GetEnvironmentVariable("LOCALAPPDATA"), @"Temp\ABLinkDev");
System.Reflection.Assembly core = null, addin = null;
foreach (var a in System.AppDomain.CurrentDomain.GetAssemblies()) { var n = a.GetName(); if (n.Version.ToString() == "2.0.0." + v) { if (n.Name == "AB.LinkManager.Core") core = a; if (n.Name == "AB.LinkManager.Addin") addin = a; } }
if (core == null) core = System.Reflection.Assembly.Load(System.IO.File.ReadAllBytes(System.IO.Path.Combine(dev, "v" + v, "AB.LinkManager.Core.dll")));
var c = core;
System.AppDomain.CurrentDomain.AssemblyResolve += (s, e) => e.Name.StartsWith("AB.LinkManager.Core, Version=2.0.0." + v) ? c : null;
if (addin == null) addin = System.Reflection.Assembly.Load(System.IO.File.ReadAllBytes(System.IO.Path.Combine(dev, "v" + v, "AB.LinkManager.Addin.dll")));
return (string)addin.GetType("AB.LinkManager.Addin.Diagnostics.DevHarness").GetMethod("Probe").Invoke(null, null);
