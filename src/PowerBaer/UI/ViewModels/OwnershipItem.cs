using PowerBaer.Core;

namespace PowerBaer.UI.ViewModels;

/// <summary>Zuständigkeit für einen Bereich samt Konfliktwarnung.</summary>
public sealed class OwnershipItem : Observable
{
    private readonly Action<ControlArea, ControlOwner> _choose;
    private bool _isExtern;
    private string _externLabel = "";
    private string _profileNote = "";
    private string _detected = "";
    private string _conflictText = "";
    private string _handOverText = "";

    public OwnershipItem(ControlArea area, Action<ControlArea, ControlOwner> choose)
    {
        Area = area;
        _choose = choose;
        HandOverCommand = new RelayCommand(() => _choose(Area, ControlOwner.Extern), () => HasConflict);
    }

    public ControlArea Area { get; }
    public string GroupName => "Owner" + Area;
    public string Title => "Zuständigkeit: " + ControlPolicy.Label(Area);

    private string Example => Area switch
    {
        ControlArea.Luefter => "Fan Control",
        ControlArea.GpuLimit => "MSI Afterburner",
        _ => "Armoury Crate"
    };

    private string Consequence => Area switch
    {
        ControlArea.Luefter => "PowerBär gibt dann nur die selbst festgesetzten Ausgänge an die Automatik zurück und liest danach nur noch.",
        ControlArea.GpuLimit => "PowerBär ändert dann kein GPU-Limit, auch nicht über Profile oder das Gesamtbudget.",
        _ => "PowerBär wechselt dann keinen Energieplan und ändert keine CPU-Werte, auch nicht über Profile oder das Gesamtbudget."
    };

    public bool IsPowerBaer
    {
        get => !_isExtern;
        set { if (value && _isExtern) _choose(Area, ControlOwner.PowerBaer); }
    }

    public bool IsExtern
    {
        get => _isExtern;
        set { if (value && !_isExtern) _choose(Area, ControlOwner.Extern); }
    }

    public string ExternLabel { get => _externLabel; private set => Set(ref _externLabel, value); }

    public string ProfileNote
    {
        get => _profileNote;
        private set { Set(ref _profileNote, value); Raise(nameof(HasProfileNote)); }
    }

    public bool HasProfileNote => ProfileNote.Length > 0;
    public string Detected { get => _detected; private set => Set(ref _detected, value); }

    public string ConflictText
    {
        get => _conflictText;
        private set { Set(ref _conflictText, value); Raise(nameof(HasConflict)); }
    }

    public bool HasConflict => ConflictText.Length > 0;
    public string HandOverText { get => _handOverText; private set => Set(ref _handOverText, value); }
    public RelayCommand HandOverCommand { get; }

    /// <param name="forcingProfile">Name des aktiven Profils, falls es den Bereich abgibt.</param>
    /// <param name="writes">false im Nur-Lesen-Modus: Dann kann nichts gegeneinander arbeiten.</param>
    public void Update(ControlOwner global, string? forcingProfile, IReadOnlyList<ExternalTool> tools, bool writes)
    {
        _isExtern = global == ControlOwner.Extern;
        Raise(nameof(IsExtern));
        Raise(nameof(IsPowerBaer));

        var relevant = tools.Where(t => t.Areas.Contains(Area)).Select(t => t.Name).ToList();
        ExternLabel = $"Externes Tool (z. B. {relevant.FirstOrDefault() ?? Example}) hat Vorrang – PowerBär liest nur aus";
        ProfileNote = !_isExtern && forcingProfile is not null
            ? $"Das aktive Profil „{forcingProfile}“ gibt diesen Bereich ab. Solange es aktiv ist, liest PowerBär hier nur aus."
            : "";
        Detected = relevant.Count > 0
            ? $"Läuft gerade: {string.Join(", ", relevant)}. {Consequence}"
            : $"Kein passendes Fremdprogramm erkannt. {Consequence}";

        var active = !_isExtern && forcingProfile is null;
        ConflictText = writes && active && relevant.Count > 0
            ? $"Konflikt möglich: {string.Join(" und ", relevant)} {(relevant.Count == 1 ? "läuft" : "laufen")}, und PowerBär darf hier ebenfalls steuern. " +
              "Zwei Programme am selben Regler überschreiben sich gegenseitig."
            : "";
        HandOverText = relevant.Count > 0 ? $"Steuerung an {relevant[0]} abgeben" : "";
    }
}
