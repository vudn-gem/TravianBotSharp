using MainCore.UI.ViewModels.Abstract;

namespace MainCore.UI.ViewModels.UserControls
{
    public partial class ConquestImportRowViewModel : ViewModelBase
    {
        public ConquestImportRowViewModel(ConquestImportRow row)
        {
            Row = row;
            CatapultTargets = ConquestCatapultTargets.Options
                .Where(option => option.Value is { } value && row.CatapultTargets.Contains(value))
                .ToArray();
            if (row.CatapultTargets.Count == 1) CatapultTarget = row.CatapultTargets[0];
        }

        public ConquestImportRow Row { get; }
        public string Source => $"{Row.Sheet} / {Row.RowNumber}";
        public string Origin => $"{Row.Village.Name} ({Row.Village.X}|{Row.Village.Y})";
        public string Target => $"({Row.TargetX}|{Row.TargetY})";
        public int Waves => Row.Troops.Count;
        public string Troops => string.Join(", ", Row.Troops.Select(wave => string.Join("/", wave)));
        public DateTime PrepareAt => Row.PrepareAt;
        public DateTime ArrivalAt => Row.ArrivalAt;
        public DateTime SendAt => Row.SendAt;
        public string TimingSettings => $"Speed {Row.Speed}; TS {Row.Village.TournamentSquareLevel}; " +
            $"boots {Row.Boots}%; artifact {Row.Artifact}; delay {Row.Delay}s; prepare {Row.PrepareSeconds}s";
        public string Warning => Row.Warning;
        public IReadOnlyList<ConquestCatapultTarget> CatapultTargets { get; }

        [Reactive]
        private bool _selected = true;

        [Reactive]
        private int? _catapultTarget;
    }
}
