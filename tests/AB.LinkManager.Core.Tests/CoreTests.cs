using System;
using System.Collections.Generic;
using System.Linq;
using AB.LinkManager.Core;
using AB.LinkManager.Core.Acc;

namespace AB.LinkManager.Core.Tests
{
    internal static class JsonTests
    {
        [Test]
        public static void ParsesNestedValues()
        {
            object root = Json.Parse("{\"a\": {\"b\": [1, 2.5, \"x\", true, null]}, \"s\": \"q\\\"\\u00e9\\n\"}");
            List<object> list = Json.Arr(root, "a", "b");
            Assert.Equal(5, list.Count, "array length");
            Assert.Equal(1.0, (double)list[0], "number");
            Assert.Equal("x", (string)list[2], "string");
            Assert.Equal(true, (bool)list[3], "bool");
            Assert.True(list[4] == null, "null");
            Assert.Equal("q\"é\n", Json.Str(root, "s"), "escapes");
        }

        [Test]
        public static void MissingPathsAreNullNotErrors()
        {
            object root = Json.Parse("{\"a\": 1}");
            Assert.True(Json.Str(root, "x", "y") == null, "missing string");
            Assert.Equal(0, Json.Arr(root, "nope").Count, "missing array is empty");
            Assert.True(Json.Str(root, "a") == null, "number read as string is null");
        }

        [Test]
        public static void MalformedJsonSaysWhere()
        {
            try { Json.Parse("{\"a\": [1, 2}"); }
            catch (FormatException ex) { Assert.True(ex.Message.Contains("character"), "position in message"); return; }
            throw new AssertionException("no error for malformed JSON");
        }

        [Test]
        public static void WriteThenParseRoundTrips()
        {
            var data = new Dictionary<string, object>
            {
                ["name"] = "Tower \"B\"\t",
                ["n"] = 42,
                ["ok"] = false,
                ["list"] = new List<object> { "a", 1.5 },
                ["empty"] = new Dictionary<string, object>()
            };
            object back = Json.Parse(Json.Write(data));
            Assert.Equal("Tower \"B\"\t", Json.Str(back, "name"), "string");
            Assert.Equal(42L, Json.Long(back, "n").Value, "int");
            Assert.Equal(false, Json.Bool(back, "ok").Value, "bool");
            Assert.Equal(2, Json.Arr(back, "list").Count, "list");
        }
    }

    internal static class AccParserTests
    {
        // Shape of a real APS folder-contents reply, trimmed: one subfolder, a cloud model,
        // an uploaded (non-cloud) .rvt and a PDF.
        private const string FolderReply = @"{
          ""data"": [
            { ""type"": ""folders"", ""id"": ""urn:f2"", ""attributes"": { ""name"": ""Arch"", ""displayName"": ""Arch"" } },
            { ""type"": ""items"", ""id"": ""urn:item1"", ""relationships"": { ""tip"": { ""data"": { ""type"": ""versions"", ""id"": ""urn:item1?version=7"" } } } },
            { ""type"": ""items"", ""id"": ""urn:item2"", ""relationships"": { ""tip"": { ""data"": { ""type"": ""versions"", ""id"": ""urn:item2?version=1"" } } } },
            { ""type"": ""items"", ""id"": ""urn:item3"", ""relationships"": { ""tip"": { ""data"": { ""type"": ""versions"", ""id"": ""urn:item3?version=2"" } } } }
          ],
          ""included"": [
            { ""type"": ""versions"", ""id"": ""urn:item1?version=7"", ""attributes"": {
                ""name"": ""PRJ-ZZ-XX-M3-A-0001.rvt"", ""versionNumber"": 7, ""storageSize"": 1048576,
                ""lastModifiedTime"": ""2026-09-30T10:15:00.000Z"", ""lastModifiedUserName"": ""A. User"",
                ""extension"": { ""data"": { ""revitProjectVersion"": 2024, ""originalItemUrn"": ""urn:item1"", ""projectGuid"": ""6b2c7c6e-6f4c-4d58-9a9b-8e6f2a1f0c11"", ""modelGuid"": ""0d3c1f2a-5b6e-4a7c-8d9e-0f1a2b3c4d5e"" } } } },
            { ""type"": ""versions"", ""id"": ""urn:item2?version=1"", ""attributes"": { ""name"": ""Uploaded.rvt"", ""versionNumber"": 1 } },
            { ""type"": ""versions"", ""id"": ""urn:item3?version=2"", ""attributes"": { ""name"": ""Sheet.pdf"", ""versionNumber"": 2 } }
          ],
          ""links"": { ""next"": { ""href"": ""https://developer.api.autodesk.com/next-page"" } }
        }";

        [Test]
        public static void FolderContentsJoinItemsToTheirTipVersion()
        {
            var project = new AccProject { Id = "b.p1", Name = "Tower" };
            var folder = new AccFolder { Id = "urn:f1", Name = "Project Files", Project = project };
            var contents = new AccFolderContents();
            object page = Json.Parse(FolderReply);
            AccParser.FolderContents(page, folder, contents);

            Assert.Equal(1, contents.Folders.Count, "subfolders");
            Assert.Equal("Project Files / Arch", contents.Folders[0].Path, "subfolder path");
            Assert.Equal(2, contents.Models.Count, "only .rvt files are models");

            AccModel cloud = contents.Models.Single(m => m.Name.StartsWith("PRJ"));
            Assert.True(cloud.IsCloudModel, "cloud model has GUIDs");
            Assert.Equal(7, cloud.VersionNumber, "version");
            Assert.Equal(2024, cloud.RevitVersion, "Revit release");
            Assert.True(!cloud.IsCopy, "original: originalItemUrn is its own item");
            Assert.True(new AccModel { ItemId = "urn:a", OriginalItemId = "urn:b" }.IsCopy, "copy: originalItemUrn is another item");
            Assert.Equal(1048576L, cloud.SizeBytes, "size");
            Assert.Equal("PRJ-ZZ-XX-M3-A-0001", cloud.Title, "title");
            Assert.Equal(new DateTime(2026, 9, 30, 10, 15, 0, DateTimeKind.Utc), cloud.ModifiedUtc, "modified (UTC)");
            Assert.True(!contents.Models.Single(m => m.Name == "Uploaded.rvt").IsCloudModel, "uploaded .rvt is not a cloud model");
            Assert.Equal("https://developer.api.autodesk.com/next-page", AccParser.NextPage(page), "next page (object form)");
        }

        [Test]
        public static void NextPageAlsoReadsTheStringForm()
        {
            Assert.Equal("u2", AccParser.NextPage(Json.Parse("{\"links\":{\"next\":\"u2\"}}")), "string form");
            Assert.True(AccParser.NextPage(Json.Parse("{\"links\":{}}")) == null, "last page");
        }
    }

    internal static class NameTests
    {
        [Test]
        public static void NormalizeDropsPathAndExtension()
        {
            Assert.Equal("Arch Model", ModelNames.Normalize("  Arch Model.RVT "), "extension, case, spaces");
            Assert.Equal("Arch", ModelNames.Normalize(@"C:\Models\Arch.rvt"), "local path");
            Assert.Equal("Arch", ModelNames.Normalize("Autodesk Docs://Tower/Arch.rvt"), "cloud path");
            Assert.True(ModelNames.Same("arch.rvt", "ARCH"), "same model");
        }

        [Test]
        public static void CloudProjectNameIsTheFirstSegment()
        {
            Assert.Equal("Tower B", ModelNames.CloudProjectName("Autodesk Docs://Tower B/Arch.rvt"), "ACC");
            Assert.Equal("Tower B", ModelNames.CloudProjectName("BIM 360://Tower B/Project Files/Arch.rvt"), "BIM 360");
            Assert.True(ModelNames.CloudProjectName(@"C:\Models\Arch.rvt") == null, "local path");
        }
    }

    internal static class WorksetPatternTests
    {
        private const string Iso = "PRJ-ZZ-XX-M3-A-0001.rvt";

        [Test]
        public static void DefaultPatternUsesTheFileName()
        {
            Assert.Equal("Z-Link-RVT-PRJ-ZZ-XX-M3-A-0001", new WorksetPattern(null).Apply(Iso), "default");
        }

        [Test]
        public static void AllTokensExpandAndCaseDoesNotMatter()
        {
            var p = new WorksetPattern("Link - {part5} - {PART4} ({folder}, {Project})");
            Assert.Equal("Link - A - M3 (Arch, Tower)", p.Apply(Iso, "Arch", "Tower"), "tokens");
            Assert.True(p.Problem() == null, "valid pattern");
        }

        [Test]
        public static void PartsSplitOnUnderscoreToo()
        {
            Assert.Equal("MEP", new WorksetPattern("{Part2}").Apply("Tower_MEP_Central.rvt"), "underscore");
        }

        [Test]
        public static void MissingPartsLeaveNoDanglingSeparators()
        {
            Assert.Equal("Link - Arch", new WorksetPattern("Link - {Part9} - {FileName}").Apply("Arch.rvt"), "spaced");
            Assert.Equal("Link-Arch", new WorksetPattern("Link-{Part9}-{FileName}").Apply("Arch.rvt"), "tight");
        }

        [Test]
        public static void ResultIsAlwaysAValidWorksetName()
        {
            string name = new WorksetPattern("Link: {FileName} [old]").Apply("A;B.rvt");
            Assert.True(WorksetNames.Problem(name) == null, "valid: " + name);
        }

        [Test]
        public static void TyposAreReported()
        {
            var p = new WorksetPattern("Link-{FileNme}-{Part0}");
            IList<string> unknown = p.UnknownTokens();
            Assert.True(unknown.Contains("{FileNme}") && unknown.Contains("{Part0}"), "unknown tokens: " + string.Join(",", unknown));
            Assert.True(p.Problem() != null, "problem reported");
            Assert.True(new WorksetPattern("Link {File Name}").Problem() != null, "braces that are not a token");
        }
    }

    internal static class PresetTests
    {
        [Test]
        public static void PresetRoundTripsThroughJson()
        {
            var preset = new LinkPreset { Name = "Tower links", SavedUtc = new DateTime(2026, 10, 6, 8, 0, 0, DateTimeKind.Utc) };
            preset.Options.Placement = LinkPlacement.SharedCoordinates;
            preset.Options.Attachment = true;
            preset.Options.Pin = false;
            preset.Options.WorksetMode = WorksetMode.Named;
            preset.Options.WorksetName = "Links";
            preset.Models.Add(new PresetModel
            {
                Name = "Arch.rvt", Region = "US",
                ProjectGuid = Guid.NewGuid().ToString(), ModelGuid = Guid.NewGuid().ToString(), Workset = "Z-Arch"
            });

            LinkPreset back = LinkPreset.FromJson(preset.ToJson());
            Assert.Equal("Tower links", back.Name, "name");
            Assert.Equal(preset.SavedUtc, back.SavedUtc, "saved");
            Assert.Equal(LinkPlacement.SharedCoordinates, back.Options.Placement, "placement");
            Assert.Equal(true, back.Options.Attachment, "attachment");
            Assert.Equal(false, back.Options.Pin, "pin");
            Assert.Equal(WorksetMode.Named, back.Options.WorksetMode, "workset mode");
            Assert.Equal(1, back.Models.Count, "models");
            Assert.True(back.Models[0].HasCloudIdentity, "cloud identity");
            Assert.Equal("Z-Arch", back.Models[0].Workset, "per-model workset");
        }

        [Test]
        public static void UnknownValuesFallBackToDefaults()
        {
            LinkPreset p = LinkPreset.FromJson("{\"options\":{\"placement\":\"Sideways\"},\"models\":[{\"name\":\"A.rvt\"}]}");
            Assert.Equal(LinkPlacement.InternalOrigin, p.Options.Placement, "placement");
            Assert.Equal(true, p.Options.Pin, "pin default");
            Assert.True(!p.Models[0].HasCloudIdentity, "no GUIDs");
        }
    }

    internal static class ReloadMatcherTests
    {
        private static AccModel Model(string name, string folder) => new AccModel
        {
            Name = name,
            ProjectGuid = Guid.NewGuid().ToString(),
            ModelGuid = Guid.NewGuid().ToString(),
            Folder = new AccFolder { Name = folder }
        };

        [Test]
        public static void MatchesByNameAndLeavesAmbiguityToTheUser()
        {
            var models = new List<AccModel>
            {
                Model("Arch.rvt", "WIP"),
                Model("MEP.rvt", "WIP"), Model("MEP.rvt", "Shared"),
                new AccModel { Name = "Struct.rvt" } // uploaded, not a cloud model
            };
            List<ReloadMatch> m = ReloadMatcher.Match(new[] { "arch", "MEP.rvt", "Struct", "Civil" }, models);

            Assert.True(m[0].Chosen != null, "single match chosen");
            Assert.Equal(2, m[1].Candidates.Count, "two candidates");
            Assert.True(m[1].Chosen == null, "ambiguous not chosen");
            Assert.True(m[2].Chosen == null, "non-cloud model never offered");
            Assert.Equal(0, m[3].Candidates.Count, "no match");
        }
    }

    internal static class CsvTests
    {
        [Test]
        public static void ExcelWouldMisreadTheseSoTheyAreGuarded()
        {
            Assert.Equal("\"=\"\"+ Link_A\"\"\"", Csv.Escape("+ Link_A"), "formula-like (guard, then CSV quoting)");
            Assert.Equal("\"=\"\"01\"\"\"", Csv.Escape("01"), "leading zero");
            Assert.Equal("\"a,b\"", Csv.Escape("a,b"), "comma quoted");
            Assert.Equal("Arch", Csv.Escape("Arch"), "plain");
        }
    }

    internal static class ModelListTests
    {
        private static readonly AccProject Project = new AccProject { Id = "b.p1", Name = "DIRIYAH SQUARE-AGA", Region = "US" };
        private const string ProjectGuid = "5b2de991-6e0b-4138-b0e3-531c41bafd9e";

        private static AccModel Model(string name, string folder, string modelGuid, string type = "multiuser", string copyOf = null)
        {
            return new AccModel
            {
                ItemId = "urn:" + folder + "/" + name,
                Name = name,
                ProjectGuid = modelGuid == null ? null : ProjectGuid,
                ModelGuid = modelGuid,
                ModelType = type,
                OriginalItemId = copyOf ?? "urn:" + folder + "/" + name,
                Folder = new AccFolder { Name = folder, Project = Project }
            };
        }

        /// <summary>A model below nested folders, e.g. Deep("A.rvt", guid, "B027_MEPF", "Consumed").</summary>
        private static AccModel Deep(string name, string modelGuid, params string[] folders)
        {
            AccFolder folder = null;
            foreach (string f in folders) folder = new AccFolder { Name = f, Project = Project, Parent = folder };
            AccModel model = Model(name, folders[folders.Length - 1], modelGuid);
            model.Folder = folder;
            return model;
        }

        [Test]
        public static void LineIsExactlyTheFormatBatchToolsRead()
        {
            // A line taken from a list Bird Tools wrote for this project.
            AccModel model = Model("DG-DSQ-311-0513-SSA-DDE-DR-A00-0048000.rvt", "WIP", "2AE3B61F-9365-49a7-892c-b9211d7141da");
            Assert.Equal(
                "file:,Autodesk Docs://DIRIYAH SQUARE-AGA/DG-DSQ-311-0513-SSA-DDE-DR-A00-0048000.rvt,BIM 360 Model,5b2de991-6e0b-4138-b0e3-531c41bafd9e,2ae3b61f-9365-49a7-892c-b9211d7141da,,US",
                CloudModelList.Line(model), "line");

            model.Folder.Project = new AccProject { Name = "P" };
            Assert.True(CloudModelList.Line(model).EndsWith(",,US"), "region falls back to US when ACC does not say");
        }

        [Test]
        public static void OnlyOriginalWorksharedCloudModelsAreListed()
        {
            const string a = "00000001-9365-49a7-892c-b9211d7141da", b = "00000002-9365-49a7-892c-b9211d7141da",
                         c = "00000003-9365-49a7-892c-b9211d7141da", d = "00000004-9365-49a7-892c-b9211d7141da";
            var models = new List<AccModel>
            {
                Model("ME.rvt", "WIP", a),
                Model("ME.rvt", "Consumed", b, copyOf: "urn:WIP/ME.rvt"),
                Model("Single.rvt", "WIP", c, type: "singleuser"),
                Model("Uploaded.rvt", "WIP", null, type: null),
                Model("NoType.rvt", "WIP", d, type: null),
                Model("ME again.rvt", "Z", a),
                Model("DR.rvt", "consumed", "00000005-9365-49a7-892c-b9211d7141da"),
                Deep("FP.rvt", "00000006-9365-49a7-892c-b9211d7141da", "B027_MEPF", "Consumed", "B027_ME"),
                Deep("PL.rvt", "00000007-9365-49a7-892c-b9211d7141da", "B027_MEPF", "Not Consumed")
            };
            List<ModelListEntry> entries = CloudModelList.Decide(models);
            ModelListStatus Of(string name, string folder) => entries.Single(e => e.Model.Name == name && e.Model.Folder.Name == folder).Status;

            Assert.Equal(ModelListStatus.Listed, Of("ME.rvt", "WIP"), "workshared original");
            Assert.Equal(ModelListStatus.Copy, Of("ME.rvt", "Consumed"), "consumed copy");
            Assert.Equal(ModelListStatus.NotWorkshared, Of("Single.rvt", "WIP"), "cloud model without worksharing");
            Assert.Equal(ModelListStatus.UploadedFile, Of("Uploaded.rvt", "WIP"), "uploaded .rvt");
            Assert.Equal(ModelListStatus.Listed, Of("NoType.rvt", "WIP"), "a cloud model ACC does not describe is kept, not dropped");
            Assert.Equal(ModelListStatus.Duplicate, Of("ME again.rvt", "Z"), "same model GUID twice");
            Assert.Equal(ModelListStatus.ConsumedFolder, Of("DR.rvt", "consumed"), "an ORIGINAL saved in a Consumed folder is skipped too");
            Assert.Equal(ModelListStatus.ConsumedFolder, Of("FP.rvt", "B027_ME"), "Consumed anywhere above the model");
            Assert.Equal(ModelListStatus.Listed, Of("PL.rvt", "Not Consumed"), "only a folder named exactly Consumed");

            List<string> lines = CloudModelList.Lines(entries);
            Assert.Equal(3, lines.Count, "listed lines");
            Assert.True(lines[0].Contains("/ME.rvt,") && lines[1].Contains("/NoType.rvt,") && lines[2].Contains("/PL.rvt,"), "sorted by file name");
            Assert.True(CloudModelList.Summary(entries).StartsWith("3 workshared cloud model(s) listed out of 9"), "summary");
            Assert.True(CloudModelList.Summary(entries).Contains("2 in Consumed folders"), "summary names the Consumed rule");
        }

        [Test]
        public static void TickedModelsAreListedAsTicked()
        {
            AccModel original = Model("B.rvt", "WIP", "00000001-9365-49a7-892c-b9211d7141da");
            AccModel copy = Model("A.rvt", "Shared", "00000002-9365-49a7-892c-b9211d7141da", copyOf: "urn:WIP/A.rvt");
            AccModel single = Model("C.rvt", "WIP", "00000003-9365-49a7-892c-b9211d7141da", type: "singleuser");
            AccModel consumed = Deep("D.rvt", "00000004-9365-49a7-892c-b9211d7141da", "B027_MEPF", "Consumed");
            AccModel uploaded = Model("E.rvt", "WIP", null, type: null);

            List<ModelListEntry> entries = CloudModelList.Ticked(new[] { original, copy, single, consumed, uploaded });
            List<string> lines = CloudModelList.Lines(entries);
            Assert.Equal(4, lines.Count, "every ticked model with GUIDs is listed, whatever it is");
            Assert.Equal(CloudModelList.Line(copy), lines[0], "same line format, sorted by file name");
            Assert.Equal(ModelListStatus.UploadedFile, entries.Single(e => e.Model == uploaded).Status, "no GUIDs, no line");

            Assert.True(CloudModelList.WhyNotTickable(uploaded) != null, "an uploaded file cannot be ticked");
            Assert.True(new[] { original, copy, single, consumed }.All(m => CloudModelList.WhyNotTickable(m) == null), "everything else can");
            Assert.Equal(string.Empty, CloudModelList.NoteFor(original), "nothing to say about an original");
            Assert.Equal("Copy of another model", CloudModelList.NoteFor(copy), "copy note");
            Assert.Equal("Cloud model without worksharing", CloudModelList.NoteFor(single), "not workshared note");
            Assert.Equal("In a Consumed folder", CloudModelList.NoteFor(consumed), "Consumed note");

            string name = original.Project.Name;
            Assert.Equal(CloudModelList.FileNameFor(name + "_ticked"), CloudModelList.FileNameForTicked(new[] { original, copy }), "one project");
            AccModel other = Model("F.rvt", "WIP", "00000005-9365-49a7-892c-b9211d7141da");
            other.Folder.Project = new AccProject { Name = "Other" };
            Assert.Equal("Several projects_ticked_rvt_list.txt", CloudModelList.FileNameForTicked(new[] { original, other }), "ticks from two projects");
        }

        [Test]
        public static void WholeProjectMeansProjectFilesWhenVisible()
        {
            var plans = new AccFolder { Name = "Plans" };
            var files = new AccFolder { Name = "Project Files" };
            var partial = new AccFolder { Name = "B028_MEPF" };
            Assert.Equal(1, CloudModelList.WholeProjectRoots(new[] { plans, files }).Count, "only Project Files");
            Assert.True(CloudModelList.WholeProjectRoots(new[] { plans, files })[0] == files, "Project Files chosen");
            Assert.Equal(2, CloudModelList.WholeProjectRoots(new[] { plans, partial }).Count, "partial permissions: every top folder");
        }

        [Test]
        public static void ModelTypeComesFromTheVersionAndFilesGetProperNames()
        {
            object version = Json.Parse(@"{ ""id"": ""v1"", ""attributes"": { ""name"": ""A.rvt"", ""extension"": { ""data"": {
                ""modelType"": ""singleuser"", ""projectGuid"": """ + ProjectGuid + @""", ""modelGuid"": ""00000001-9365-49a7-892c-b9211d7141da"" } } } }");
            AccModel model = AccParser.Model("urn:i1", version, new AccFolder { Name = "WIP", Project = Project });
            Assert.Equal("singleuser", model.ModelType, "model type");
            Assert.True(model.IsCloudModel && !model.IsWorkshared, "single-user cloud model is not workshared");

            Assert.Equal("A_B_rvt_list.txt", CloudModelList.FileNameFor("A/B"), "safe file name");
            Assert.True(CloudModelList.DetailsPathFor(@"C:\x\P_rvt_list.txt").EndsWith(@"x\P_rvt_list_details.csv"), "details path");
        }
    }
}
