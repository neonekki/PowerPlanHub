using System.Collections.Generic;
using System.ComponentModel;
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

    public string GuidLabel => Guid;

    /// <summary>First eight hex characters, shown under the plan name.</summary>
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

    /// <summary>False when the plan stores no explicit index and powercfg's effective value was used.</summary>
    public bool HasAcValue { get; set; }
    public bool HasDcValue { get; set; }

    /// <summary>Windows default values from DefaultPowerSchemeValues, if known.</summary>
    public bool HasDefaults { get; set; }
    public uint DefaultAc { get; set; }
    public uint DefaultDc { get; set; }

    public ValueEditor AcEditor { get; }
    public ValueEditor DcEditor { get; }

    /// <summary>Which side changed since the last successful write to Windows.</summary>
    public bool AcDirty { get; private set; }
    public bool DcDirty { get; private set; }

    public void ClearDirty()
    {
        AcDirty = false;
        DcDirty = false;
    }

    public event Action<PlanSetting>? Changed;

    public bool IsModified => HasDefaults && (_ac != DefaultAc || _dc != DefaultDc);
    public Visibility ModifiedVisibility => IsModified ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HiddenBadgeVisibility => IsHidden ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ResetVisibility => IsModified ? Visibility.Visible : Visibility.Collapsed;
    public Visibility UnitsVisibility => !string.IsNullOrEmpty(Units) && Options.Count == 0
        ? Visibility.Visible : Visibility.Collapsed;

    public string DefaultSummary => HasDefaults
        ? $"Default: AC {FormatValue(DefaultAc)}  ·  DC {FormatValue(DefaultDc)}"
        : "No Windows default recorded";

    public string FormatValue(uint value)
    {
        if (Options.Count > 0)
        {
            var opt = Options.FirstOrDefault(o => o.Value == value);
            if (opt != null) return opt.Name;
        }
        return string.IsNullOrEmpty(Units) ? value.ToString() : $"{value} {Units}";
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
            if (Options.Count > 0) parts.Add(Options.Count + " options");
            else if (Max > Min) parts.Add(Min + " – " + Max);
            if (!string.IsNullOrEmpty(Units)) parts.Add(Units);
            if (IsHidden) parts.Add("hidden");
            return string.Join("  ·  ", parts);
        }
    }

    public void SetValue(bool ac, uint value)
    {
        if (ac)
        {
            if (_ac == value) return;
            Ac = value;
            AcDirty = true;
        }
        else
        {
            if (_dc == value) return;
            Dc = value;
            DcDirty = true;
        }
        Raise(nameof(IsModified));
        Raise(nameof(ModifiedVisibility));
        Raise(nameof(ResetVisibility));
        Changed?.Invoke(this);
    }

    public void SyncAcToDc()
    {
        DcEditor.Raw = Ac;
    }

    public void SyncDcToAc()
    {
        AcEditor.Raw = Dc;
    }

    public void ResetToDefault()
    {
        if (!HasDefaults) return;
        AcEditor.Raw = DefaultAc;
        DcEditor.Raw = DefaultDc;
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
    public Visibility SliderVisibility =>
        !IsEnumerated && _owner.Max > _owner.Min && _owner.Max <= 1_000_000 ? Visibility.Visible : Visibility.Collapsed;

    public uint Raw
    {
        get => _isAc ? _owner.Ac : _owner.Dc;
        set
        {
            _owner.SetValue(_isAc, value);
            Raise();
            Raise(nameof(Value));
        }
    }

    public double Value
    {
        get => Raw;
        set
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
            Raw = (uint)v;
        }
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

public sealed class SettingDiffRow
{
    public string SubgroupName { get; init; } = "";
    public string SettingName { get; init; } = "";
    public string SettingId { get; init; } = "";
    public string SubgroupId { get; init; } = "";
    public string PlanAAc { get; init; } = "";
    public string PlanADc { get; init; } = "";
    public string PlanBAc { get; init; } = "";
    public string PlanBDc { get; init; } = "";
    public bool AcDiffers { get; init; }
    public bool DcDiffers { get; init; }
    public bool IsDifferent => AcDiffers || DcDiffers;
    public bool IsHidden { get; init; }
    public uint RawBAc { get; init; }
    public uint RawBDc { get; init; }
}
