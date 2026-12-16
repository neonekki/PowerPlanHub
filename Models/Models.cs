using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;

namespace PowerPlanHub.Models;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

public sealed class PowerPlan : Observable
{
    private string _name = "";
    private string _description = "";
    private bool _isActive;

    public PowerPlan(string guid, string name, string description)
    {
        Guid = guid;
        _name = name;
        _description = description;
    }

    public string Guid { get; }

    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    public string Description
    {
        get => _description;
        set => Set(ref _description, value);
    }

    public bool IsActive
    {
        get => _isActive;
        set => Set(ref _isActive, value);
    }

    public string ShortGuid => Guid.Length >= 8 ? Guid[..8].ToUpperInvariant() : Guid.ToUpperInvariant();
}

public sealed class PowerSubgroup
{
    public string Id { get; init; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsHidden { get; init; }
    public List<PlanSetting> Settings { get; } = new();
}

public sealed class SettingOption
{
    public uint Value { get; init; }
    public string Name { get; init; } = "";
}

public sealed class PlanSetting : Observable
{
    private string _name = "";
    private string _description = "";
    private uint _ac;
    private uint _dc;

    public PlanSetting()
    {
        AcEditor = new ValueEditor(this, true);
        DcEditor = new ValueEditor(this, false);
    }

    public string SubgroupId { get; init; } = "";
    public string SubgroupName { get; init; } = "";
    public string SettingId { get; init; } = "";
    public string Units { get; init; } = "";
    public uint Min { get; init; }
    public uint Max { get; init; }
    public uint Increment { get; init; } = 1;
    public bool IsHidden { get; init; }
    public List<SettingOption> Options { get; } = new();

    public bool HasAcValue { get; set; }
    public bool HasDcValue { get; set; }

    public bool HasDefaults { get; set; }
    public uint DefaultAc { get; set; }
    public uint DefaultDc { get; set; }

    public ValueEditor AcEditor { get; }
    public ValueEditor DcEditor { get; }

    /// <summary>Monotonically increasing revision per side so in-flight writes never clear newer edits.</summary>
    public long AcRevision { get; private set; }
    public long DcRevision { get; private set; }
    public long AcAppliedRevision { get; private set; }
    public long DcAppliedRevision { get; private set; }

    public bool AcDirty => AcRevision != AcAppliedRevision;
    public bool DcDirty => DcRevision != DcAppliedRevision;

    public void MarkApplied(long acRevision, long dcRevision)
    {
        if (acRevision > AcAppliedRevision) AcAppliedRevision = acRevision;
        if (dcRevision > DcAppliedRevision) DcAppliedRevision = dcRevision;
    }

    public void InitializeValues(uint ac, uint dc)
    {
        _ac = ac;
        _dc = dc;
        AcRevision = AcAppliedRevision = 0;
        DcRevision = DcAppliedRevision = 0;
        AcEditor.NotifyAll();
        DcEditor.NotifyAll();
        RefreshModifiedState();
    }

    public event Action<PlanSetting>? Changed;

    public bool IsModified => HasDefaults && (_ac != DefaultAc || _dc != DefaultDc);
    public Visibility ModifiedVisibility => IsModified ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HiddenBadgeVisibility => IsHidden ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ResetVisibility => IsModified ? Visibility.Visible : Visibility.Collapsed;
    public Visibility UnitsVisibility => !string.IsNullOrEmpty(Units) && Options.Count == 0
        ? Visibility.Visible : Visibility.Collapsed;

    public string DefaultSummary => HasDefaults
        ? $"Default: AC {FormatValue(DefaultAc)} · DC {FormatValue(DefaultDc)}"
        : "No Windows default recorded";

    public string FormatValue(uint value)
    {
        if (Options.Count > 0)
        {
            var opt = Options.FirstOrDefault(o => o.Value == value);
            if (opt != null) return opt.Name;
        }
        return string.IsNullOrEmpty(Units) ? value.ToString(CultureInfo.InvariantCulture) : $"{value} {Units}";
    }

    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
    }

    public string Description
    {
        get => _description;
        set => Set(ref _description, value);
    }

    public uint Ac
    {
        get => _ac;
        private set => Set(ref _ac, value);
    }

    public uint Dc
    {
        get => _dc;
        private set => Set(ref _dc, value);
    }

    public string Hint
    {
        get
        {
            var parts = new List<string>(3);
            if (Options.Count > 0) parts.Add($"{Options.Count} options");
            else if (Max > Min) parts.Add($"{Min}–{Max}");
            if (!string.IsNullOrEmpty(Units)) parts.Add(Units);
            if (IsHidden) parts.Add("hidden");
            return string.Join(" · ", parts);
        }
    }

    public void SetValue(bool ac, uint value)
    {
        if (ac)
        {
            if (_ac == value) return;
            Ac = value;
            AcRevision++;
            AcEditor.NotifyAll();
        }
        else
        {
            if (_dc == value) return;
            Dc = value;
            DcRevision++;
            DcEditor.NotifyAll();
        }
        RefreshModifiedState();
        Changed?.Invoke(this);
    }

    public void SyncAcToDc() => SetValue(false, Ac);
    public void SyncDcToAc() => SetValue(true, Dc);

    public void ResetToDefault()
    {
        if (!HasDefaults) return;
        SetValue(true, DefaultAc);
        SetValue(false, DefaultDc);
    }

    public void RefreshModifiedState()
    {
        Raise(nameof(IsModified));
        Raise(nameof(ModifiedVisibility));
        Raise(nameof(ResetVisibility));
        Raise(nameof(DefaultSummary));
    }
}

/// <summary>One editable value box: the plugged-in (AC) or battery (DC) index of a setting.</summary>
public sealed class ValueEditor : Observable
{
    private readonly PlanSetting _owner;
    private readonly bool _isAc;

    public ValueEditor(PlanSetting owner, bool isAc)
    {
        _owner = owner;
        _isAc = isAc;
    }

    public List<SettingOption> Options => _owner.Options;
    public string Units => _owner.Units;
    public Visibility UnitsVisibility => _owner.UnitsVisibility;
    public double Min => _owner.Min;
    public double Max => _owner.Max;
    public double Increment => _owner.Increment == 0 ? 1 : _owner.Increment;

    public bool IsEnumerated => _owner.Options.Count > 0;
    public Visibility EnumeratedVisibility => IsEnumerated ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NumericVisibility => IsEnumerated ? Visibility.Collapsed : Visibility.Visible;

    public string RangeHint
    {
        get
        {
            if (IsEnumerated) return $"{Options.Count} options";
            var range = _owner.Max > _owner.Min ? $"Range: {_owner.Min} – {_owner.Max}" : "Numeric value";
            var step = _owner.Increment > 1 ? $" (step {_owner.Increment})" : "";
            var unit = !string.IsNullOrEmpty(Units) ? $" {Units}" : "";
            return $"{range}{unit}{step} · Use ↑/↓ to step, Enter to apply";
        }
    }

    public uint Raw
    {
        get => _isAc ? _owner.Ac : _owner.Dc;
        set => _owner.SetValue(_isAc, value);
    }

    public void Step(int direction, int multiplier = 1)
    {
        if (IsEnumerated) return;
        double delta = (double)Increment * direction * multiplier;
        Raw = Clamp((double)Raw + delta);
    }

    /// <summary>Safe text binding for numeric TextBoxes: rejects garbage input and clamps to Min..Max.</summary>
    public string TextValue
    {
        get => Raw.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (double.TryParse(value?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                Raw = Clamp(parsed);
            Raise();
        }
    }

    private uint Clamp(double value)
    {
        double min = _owner.Min;
        double max = _owner.Max > 0 ? _owner.Max : uint.MaxValue;
        if (max < min)
        {
            min = 0;
            max = uint.MaxValue;
        }
        var v = Math.Round(value);
        if (v < min) v = min;
        if (v > max) v = max;
        return (uint)v;
    }

    internal void NotifyAll()
    {
        Raise(nameof(Raw));
        Raise(nameof(TextValue));
    }
}

/// <summary>A subgroup heading row in the flattened settings list.</summary>
public sealed class GroupHeader : Observable
{
    private bool _isCollapsed;

    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Summary { get; init; } = "";
    public string Description { get; init; } = "";

    public bool IsCollapsed
    {
        get => _isCollapsed;
        set => Set(ref _isCollapsed, value);
    }
}

public enum SettingFilterMode
{
    All,
    VisibleOnly,
    HiddenOnly,
    ModifiedOnly
}

public sealed class PowerTemplate
{
    public string Guid { get; init; } = "";
    public string Name { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string Badge { get; init; } = "";
}

public sealed class SettingDiffRow : Observable
{
    private string _planAAc = "";
    private string _planADc = "";
    private bool _acDiffers;
    private bool _dcDiffers;

    public string SubgroupName { get; init; } = "";
    public string SettingName { get; init; } = "";
    public string SettingId { get; init; } = "";
    public string SubgroupId { get; init; } = "";
    public string PlanBAc { get; init; } = "";
    public string PlanBDc { get; init; } = "";
    public bool IsHidden { get; init; }
    public uint RawBAc { get; init; }
    public uint RawBDc { get; init; }

    public string PlanAAc
    {
        get => _planAAc;
        set => Set(ref _planAAc, value);
    }

    public string PlanADc
    {
        get => _planADc;
        set => Set(ref _planADc, value);
    }

    public bool AcDiffers
    {
        get => _acDiffers;
        set
        {
            if (Set(ref _acDiffers, value)) Raise(nameof(IsDifferent));
        }
    }

    public bool DcDiffers
    {
        get => _dcDiffers;
        set
        {
            if (Set(ref _dcDiffers, value)) Raise(nameof(IsDifferent));
        }
    }

    public bool IsDifferent => AcDiffers || DcDiffers;
}
