// Read-only: the live test report (DevHarness writes it when the run ends).
string path = System.IO.Path.Combine(System.Environment.GetEnvironmentVariable("LOCALAPPDATA"), @"Temp\ABLinkDev\report.txt");
return System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path) : "No report yet.";
