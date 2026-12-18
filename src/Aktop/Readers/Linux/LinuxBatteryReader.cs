using System.Globalization;

namespace Aktop.Readers.Linux;

internal sealed class LinuxBatteryReader(string root) : IBatteryReader
{
    public LinuxBatteryReader() : this("/sys/class/power_supply") { }

    public BatteryReadResult ReadBattery()
    {
        try
        {
            return ReadSupplies();
        }
        catch (DirectoryNotFoundException)
        {
            return NoBattery.Instance;
        }
        catch (IOException)
        {
            return Unavailable.Instance;
        }
        catch (UnauthorizedAccessException)
        {
            return Unavailable.Instance;
        }
    }

    private BatteryReadResult ReadSupplies()
    {
        var batteries = new List<Pack>();
        bool? onAc = null;
        foreach (var path in Directory.EnumerateDirectories(root))
        {
            var type = Read(path, "type");
            if (type == "Mains" && Number(path, "online") is (0 or 1) and var online)
                onAc = onAc == true || online == 1;
            if (type != "Battery" || Read(path, "scope") == "Device" || Number(path, "present") == 0)
                continue;

            batteries.Add(new(Read(path, "status"), Number(path, "capacity"),
                ReadCapacity(path, "energy", "power_now"), ReadCapacity(path, "charge", "current_now")));
        }

        if (batteries.Count == 0)
            return NoBattery.Instance;

        var charging = batteries.Any(pack => pack.Status == "Charging");
        var discharging = batteries.Any(pack => pack.Status == "Discharging");
        var full = batteries.All(pack => pack.Status == "Full");
        var notCharging = batteries.Any(pack => pack.Status == "Not charging");
        if (!charging && !discharging && !full && !notCharging)
            return Unavailable.Instance;

        var state = charging ? BatteryState.Charging : discharging ? BatteryState.Discharging :
            full ? BatteryState.Full : BatteryState.NotCharging;
        onAc ??= state switch
        {
            BatteryState.Charging or BatteryState.NotCharging => true,
            BatteryState.Discharging => false,
            _ => null
        };

        var energy = batteries.Select(pack => pack.Energy).ToArray();
        var charge = batteries.Select(pack => pack.Charge).ToArray();
        // Energy and charge have different units. Weight the percentage by capacity only
        // when a common unit is available. Otherwise combine the individual percentages.
        var percent = WeightedPercent(energy) ?? WeightedPercent(charge) ?? AveragePercent(batteries);
        if (percent is not { } value)
            return Unavailable.Instance;

        var time = charging && discharging ? null :
            Estimate(batteries, energy, state) ?? Estimate(batteries, charge, state);
        return new BatteryReading(Math.Clamp(value, 0, 100), state, onAc, time);
    }

    private static TimeSpan? Estimate(List<Pack> packs, Capacity?[] capacities, BatteryState state)
    {
        if (state is not (BatteryState.Charging or BatteryState.Discharging))
            return null;

        double remaining = 0;
        double rate = 0;
        for (var i = 0; i < capacities.Length; i++)
        {
            if (capacities[i] is not { } capacity)
                return null;

            var active = packs[i].Status == (state == BatteryState.Charging ? "Charging" : "Discharging");
            if (active && capacity.Rate is not > 0)
                return null;

            rate += active ? capacity.Rate.GetValueOrDefault() : 0;
            remaining += state == BatteryState.Charging
                ? Math.Max(0, capacity.Full - capacity.Now)
                : capacity.Now;
        }

        var hours = remaining / rate;
        return hours >= 0 && hours < TimeSpan.MaxValue.TotalHours ? TimeSpan.FromHours(hours) : null;
    }

    private static double? WeightedPercent(Capacity?[] capacities) =>
        capacities.All(value => value.HasValue)
            ? 100 * capacities.Sum(value => value!.Value.Now) / capacities.Sum(value => value!.Value.Full)
            : null;

    private static double? AveragePercent(List<Pack> batteries)
    {
        double total = 0;
        foreach (var pack in batteries)
        {
            if ((pack.Energy?.Percent ?? pack.Charge?.Percent ?? pack.Capacity) is not { } percent)
                return null;
            total += percent;
        }
        return total / batteries.Count;
    }

    private static Capacity? ReadCapacity(string path, string unit, string rate) =>
        Number(path, unit + "_now") is { } now && Number(path, unit + "_full") is > 0 and var full
            ? new(now, full, Rate(path, rate)) : null;

    private static string? Read(string path, string field) => LinuxCpuFiles.ReadSensor(Path.Combine(path, field));

    private static double? Number(string path, string field) =>
        ulong.TryParse(Read(path, field), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    // Some drivers report a negative current while discharging. Status gives the direction.
    private static double? Rate(string path, string field) =>
        long.TryParse(Read(path, field), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? Math.Abs((double)value) : null;

    private readonly record struct Pack(string? Status, double? Capacity, Capacity? Energy, Capacity? Charge);
    private readonly record struct Capacity(double Now, double Full, double? Rate)
    {
        public double Percent => 100 * Now / Full;
    }
}
