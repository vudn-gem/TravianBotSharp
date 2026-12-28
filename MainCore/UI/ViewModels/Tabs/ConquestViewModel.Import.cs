using System.Collections.ObjectModel;
using System.Data.Common;
using System.Globalization;
using ExcelDataReader.Exceptions;
using MainCore.UI.ViewModels.UserControls;

namespace MainCore.UI.ViewModels.Tabs
{
    public partial class ConquestViewModel
    {
        private AccountId _importAccount = AccountId.Empty;

        public ObservableCollection<ConquestImportRowViewModel> ImportRows { get; } = [];

        [Reactive]
        private string _importSummary = "Choose an Excel workbook to preview its plans.";

        [ReactiveCommand]
        private async Task ImportExcel()
        {
            if (AccountId == AccountId.Empty)
            {
                await _dialogService.SendMessage("Warning", "Select an account first.");
                return;
            }
            if (!int.TryParse(PrepareSeconds, NumberStyles.Integer, CultureInfo.InvariantCulture, out var prepare) ||
                prepare < 0)
            {
                await _dialogService.SendMessage("Warning", "Enter a non-negative preparation time in Plan attack.");
                return;
            }
            var accountId = AccountId;
            var path = await _dialogService.OpenExcelDialog();
            if (string.IsNullOrEmpty(path)) return;
            if (accountId != AccountId) return;

            ConquestImportResult result;
            try
            {
                using var context = _contextFactory.CreateDbContext();
                var villages = context.Villages.Where(village => village.AccountId == accountId.Value)
                    .Select(village => new ConquestImportVillage(village.Id, village.Name, village.X, village.Y,
                        village.Buildings.Where(building => building.Type == BuildingEnums.TournamentSquare)
                            .Max(building => (int?)building.Level) ?? 0))
                    .ToList();
                using var stream = File.OpenRead(path);
                result = ConquestExcelImport.Read(stream, villages, DateTime.Now, prepare);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                ExcelReaderException or ArgumentException or FormatException or NotSupportedException or DbException or DbUpdateException)
            {
                await _dialogService.SendMessage("Warning", $"Could not read the Excel workbook: {ex.Message}");
                return;
            }
            if (accountId != AccountId) return;
            foreach (var diagnostic in result.Diagnostics)
                _logger.Information("Conquest Excel import {Sheet} / row {Row}: {Message}",
                    diagnostic.Sheet, diagnostic.RowNumber, diagnostic.Message);
            ImportRows.Clear();
            foreach (var row in result.Rows) ImportRows.Add(new(row));
            _importAccount = accountId;
            var issues = string.Join(Environment.NewLine,
                result.Issues.Select(issue => $"{issue.Sheet} / row {issue.RowNumber}: {issue.Message}"));
            ImportSummary = result.RecognizedSheets == 0
                ? "No compatible Plan worksheets found. Expected Troops and Time end columns."
                : $"{result.Rows.Count} plan(s) ready for review; {result.Issues.Count} invalid row(s); " +
                  $"{result.OtherVillages} row(s) belong to other villages. " +
                  $"Default preparation: {prepare} seconds; Note values override per plan." +
                  (issues.Length == 0 ? "" : Environment.NewLine + issues);
        }

        [ReactiveCommand]
        private async Task ConfirmExcelImport()
        {
            if (_importAccount == AccountId.Empty || _importAccount != AccountId)
            {
                await _dialogService.SendMessage("Warning", "Choose an Excel workbook for the current account first.");
                return;
            }
            var selected = ImportRows.Where(row => row.Selected).ToArray();
            if (selected.Length == 0)
            {
                await _dialogService.SendMessage("Warning", "Select at least one plan to import.");
                return;
            }
            var missing = selected.Where(row => row.CatapultTarget is null ||
                !ConquestCatapultTargets.Options.Any(option => option.Value == row.CatapultTarget)).ToArray();
            if (missing.Length != 0)
            {
                await _dialogService.SendMessage("Warning",
                    $"Choose a catapult target for each selected plan: {string.Join(", ", missing.Select(row => row.Source))}.");
                return;
            }
            var accountId = AccountId;
            if (!await _dialogService.SendConfirm("Import Conquest plans",
                $"Schedule {selected.Length} selected attack(s)? They will run when the account is online."))
                return;
            if (accountId != AccountId || accountId != _importAccount) return;

            using var context = _contextFactory.CreateDbContext();
            var villages = context.Villages.Where(village => village.AccountId == accountId.Value)
                .Select(village => new ConquestImportVillage(village.Id, village.Name, village.X, village.Y,
                    village.Buildings.Where(building => building.Type == BuildingEnums.TournamentSquare)
                        .Max(building => (int?)building.Level) ?? 0))
                .ToDictionary(village => village.Id);
            var imported = new List<ConquestImportRowViewModel>();
            var skipped = new List<string>();
            string? error = null;
            foreach (var item in selected)
            {
                var row = item.Row;
                if (!villages.TryGetValue(row.Village.Id, out var village) ||
                    village.X != row.Village.X || village.Y != row.Village.Y ||
                    village.TournamentSquareLevel != row.Village.TournamentSquareLevel ||
                    row.SendAt <= DateTime.Now)
                {
                    skipped.Add($"{item.Source}: village, Tournament Square or send time changed; reload the workbook.");
                    continue;
                }
                var task = ConquestExcelImport.CreateTask(accountId, row, item.CatapultTarget);
                if (task.IsFailed)
                {
                    skipped.Add($"{item.Source}: {string.Join(" ", task.Errors.Select(e => e.Message))}");
                    continue;
                }
                try
                {
                    if (_taskManager.TryAdd(task.Value)) imported.Add(item);
                    else skipped.Add($"{item.Source}: duplicate plan or village is no longer available.");
                }
                catch (Exception ex) when (ex is DbException or DbUpdateException or IOException)
                {
                    error = $"{item.Source}: {ex.Message}";
                    break;
                }
            }
            foreach (var row in imported) ImportRows.Remove(row);
            RefreshConquests();
            ImportSummary = $"{imported.Count} plan(s) scheduled; {skipped.Count} skipped." +
                (skipped.Count == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, skipped)) +
                (error is null ? "" : $"{Environment.NewLine}Import stopped: {error}");
            await _dialogService.SendMessage(error is null && skipped.Count == 0 ? "Information" : "Warning", ImportSummary);
        }
    }
}
