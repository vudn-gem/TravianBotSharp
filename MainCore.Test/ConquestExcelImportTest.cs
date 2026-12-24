using System.Globalization;
using System.IO.Compression;
using MainCore.Entities;
using MainCore.Infrasturecture.Persistence;
using MainCore.Services;
using MainCore.Tasks;
using MainCore.UI.ViewModels.UserControls;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MainCore.Test
{
    public class ConquestExcelImportTest
    {
        private static readonly DateTime Now = new(2030, 1, 1, 12, 0, 0);

        [Fact]
        public void ImportsMatchingVillagesRecalculatesAndRequiresAmbiguousTargets()
        {
            using var workbook = Workbook(Now.AddDays(1), "19/0/0/0/0/0/0/20/0/0/0", 3);
            var villages = new[]
            {
                new ConquestImportVillage(1, "Home", 10, 20, 10),
                new ConquestImportVillage(2, "Other", 11, 20, 5),
            };
            var result = ConquestExcelImport.Read(workbook, villages, Now, 120);

            result.RecognizedSheets.ShouldBe(2);
            result.Rows.Count.ShouldBe(2);
            result.OtherVillages.ShouldBe(2);
            result.Issues.Count.ShouldBe(2);
            var row = result.Rows[0];
            row.Village.Id.ShouldBe(1);
            row.Troops.Single()[7].ShouldBe(20);
            row.CatapultTargets.ShouldBe([25, 26]);
            row.Warning.ShouldContain("using TBS");
            row.SendAt.ShouldBe(ConquestPlanner.Calculate(10, 20, 30, 40, 6, 10, 0, 1, 0.4,
                Now.AddDays(1)).Value.SendAt);
            new ConquestImportRowViewModel(row).CatapultTarget.ShouldBeNull();
            ConquestExcelImport.CreateTask(new(1), row, null).IsFailed.ShouldBeTrue();
            ConquestExcelImport.CreateTask(new(1), row, 44).IsFailed.ShouldBeTrue();
            var task = ConquestExcelImport.CreateTask(new(1), row, 26).Value;
            task.Waves.Single().CatapultTarget1.ShouldBe(26);
            task.SendAt.ShouldBe(row.SendAt);
            task.VillageId.Value.ShouldBe(1);
        }

        [Theory]
        [InlineData(1, 99)]
        [InlineData(2, 4)]
        [InlineData(4, 27)]
        public void UnambiguousCatapultTargetsAreMapped(int code, int expected)
        {
            using var workbook = Workbook(Now.AddDays(1), "19/0/0/0/0/0/0/1/0/0/0", code);
            var result = ConquestExcelImport.Read(workbook,
                [new(1, "Home", 10, 20, 7)], Now, 120);
            var row = result.Rows.Single();
            row.CatapultTargets.Single().ShouldBe(expected);
            new ConquestImportRowViewModel(row).CatapultTarget.ShouldBe(expected);
        }

        [Fact]
        public void RejectsExpiredAndMalformedRows()
        {
            var villages = new[] { new ConquestImportVillage(1, "Home", 10, 20, 7) };
            using var expired = Workbook(Now.AddMinutes(1), "19/0/0/0/0/0/0/1/0/0/0", 3);
            var result = ConquestExcelImport.Read(expired, villages, Now, 120);
            result.Rows.ShouldBeEmpty();
            result.Issues.ShouldContain(issue => issue.Message.Contains("already passed"));

            using var invalid = Workbook(Now.AddDays(1), "19/0", 3);
            result = ConquestExcelImport.Read(invalid, villages, Now, 120);
            result.Rows.ShouldBeEmpty();
            result.Issues.ShouldContain(issue => issue.Message.Contains("11 non-negative"));
        }

        [Fact]
        public void ImportedPlanIsQueuedAndPersisted()
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
            using (var context = new AppDbContext(options))
            {
                context.Database.EnsureCreated();
                context.Accounts.Add(new Account { Id = 1, Username = "test", Server = "https://example.com" });
                context.Villages.Add(new Village { Id = 1, AccountId = 1, Name = "Home", X = 10, Y = 20 });
                context.SaveChanges();
            }
            var factory = Substitute.For<IDbContextFactory<AppDbContext>>();
            factory.CreateDbContext().Returns(_ => new AppDbContext(options));
            var logger = Substitute.For<Serilog.ILogger>();
            var outbox = new ReportNotificationOutbox(Path.Combine(Path.GetTempPath(), $"tbs-unused-{Guid.NewGuid():N}.db"));
            var manager = new TaskManager(new RxQueue(factory), factory, logger,
                new ReportMonitor(outbox, logger), new IncomingTroopsMonitor(outbox, TimeProvider.System));
            var now = DateTime.Now;
            using var workbook = Workbook(now.AddDays(2), "19/0/0/0/0/0/0/1/0/0/0", 3);
            var row = ConquestExcelImport.Read(workbook, [new(1, "Home", 10, 20, 7)], now, 120).Rows.Single();
            var task = ConquestExcelImport.CreateTask(new(1), row, 25).Value;

            manager.TryAdd(task).ShouldBeTrue();
            manager.GetTaskList(new(1)).OfType<ConquestTask.Task>().Single().ShouldBeSameAs(task);
            using var saved = new AppDbContext(options);
            var plan = saved.ConquestPlans.Single();
            plan.Status.ShouldBe("Scheduled");
            plan.SendAt.ShouldBe(row.SendAt);
            ConquestPlanPersistence.Restore(plan, now, true).Waves.Single().CatapultTarget1.ShouldBe(25);
        }

        private static MemoryStream Workbook(DateTime arrival, string troops, int targetCode)
        {
            var output = new MemoryStream();
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                void Add(string name, string text)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(text);
                }
                Add("[Content_Types].xml", """
                    <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                      <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                      <Default Extension="xml" ContentType="application/xml"/>
                      <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                    </Types>
                    """);
                Add("_rels/.rels", """
                    <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                      <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                    </Relationships>
                    """);
                Add("xl/workbook.xml", """
                    <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                      <sheets><sheet name="One" sheetId="1" r:id="rId1"/><sheet name="Two" sheetId="2" r:id="rId2"/></sheets>
                    </workbook>
                    """);
                Add("xl/_rels/workbook.xml.rels", """
                    <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                      <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                      <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet2.xml"/>
                      <Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
                    </Relationships>
                    """);
                Add("xl/styles.xml", """
                    <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
                      <cellXfs count="2"><xf numFmtId="0"/><xf numFmtId="22" applyNumberFormat="1"/></cellXfs>
                    </styleSheet>
                    """);
                var serial = arrival.ToOADate().ToString("R", CultureInfo.InvariantCulture);
                string Sheet(int x) => $"""
                    <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>
                      <row r="2"><c r="M2"><v>{targetCode}</v></c><c r="O2"><v>0.4</v></c></row>
                      <row r="3"><c r="K3" t="inlineStr"><is><t>Troops</t></is></c><c r="N3" t="inlineStr"><is><t>Time end</t></is></c></row>
                      <row r="6"><c r="C6"><v>30</v></c><c r="D6"><v>40</v></c><c r="E6"><v>{x}</v></c><c r="F6"><v>20</v></c><c r="G6"><v>6</v></c><c r="H6"><v>7</v></c><c r="I6"><v>0</v></c><c r="J6"><v>1</v></c><c r="K6" t="inlineStr"><is><t>{troops}</t></is></c><c r="N6" s="1"><v>{serial}</v></c></row>
                      <row r="7"><c r="C7"><v>30</v></c><c r="E7"><v>{x}</v></c><c r="F7"><v>20</v></c></row>
                      <row r="8"><c r="C8"><v>30</v></c><c r="E8"><v>99</v></c><c r="F8"><v>99</v></c></row>
                    </sheetData></worksheet>
                    """;
                Add("xl/worksheets/sheet1.xml", Sheet(10));
                Add("xl/worksheets/sheet2.xml", Sheet(11));
            }
            output.Position = 0;
            return output;
        }
    }
}
