namespace WinDictate.Core;

/// <summary>
/// Maps the saved microphone choice to a current waveIn device index. waveIn
/// indexes shift whenever devices come and go (docking, Bluetooth headsets),
/// so the device's name is the stable part of the choice.
/// </summary>
public static class MicrophoneSelector
{
    /// <summary>The WAVE_MAPPER index: whatever Windows uses as the default input.</summary>
    public const int SystemDefault = -1;

    /// <param name="savedName">Saved product name; empty when none is stored (default, or settings older than names).</param>
    /// <param name="savedIndex">Saved waveIn index, -1 for the system default.</param>
    /// <param name="currentDevices">Product names of the devices present now, by waveIn index.</param>
    /// <returns>The index to record from, or <see cref="SystemDefault"/>.</returns>
    public static int Resolve(string? savedName, int savedIndex, IReadOnlyList<string> currentDevices)
    {
        if (!string.IsNullOrWhiteSpace(savedName))
        {
            // Still at the saved index (this also picks the right one of two
            // identically named devices when nothing has moved).
            if (IsValid(savedIndex, currentDevices) && SameName(currentDevices[savedIndex], savedName))
                return savedIndex;
            for (int i = 0; i < currentDevices.Count; i++)
                if (SameName(currentDevices[i], savedName))
                    return i;
            // Earlier builds saved the WinMM name. Only a completely filled
            // 31-character buffer can be a shortened version of a longer name.
            if (IsValid(savedIndex, currentDevices) && IsExtension(savedName, currentDevices[savedIndex]))
                return savedIndex;
            int candidate = SystemDefault;
            for (int i = 0; i < currentDevices.Count; i++)
            {
                if (!IsExtension(savedName, currentDevices[i])) continue;
                if (candidate != SystemDefault) return SystemDefault;
                candidate = i;
            }
            return candidate;
        }

        // Settings written before names were stored: keep the old index-only behaviour.
        return IsValid(savedIndex, currentDevices) ? savedIndex : SystemDefault;
    }

    /// <summary>True when a name is saved but no current device has it.</summary>
    public static bool IsMissing(string? savedName, IReadOnlyList<string> currentDevices) =>
        !string.IsNullOrWhiteSpace(savedName) &&
        !currentDevices.Any(d => SameName(d, savedName) || IsExtension(savedName, d));

    internal const int ProductNameLimit = 31;

    internal static bool IsExtension(string productName, string fullName) =>
        productName.Length == ProductNameLimit && fullName.Length > ProductNameLimit &&
        fullName.StartsWith(productName, StringComparison.OrdinalIgnoreCase);

    internal static bool MatchesSelection(string name, int index, IReadOnlyList<string> devices,
        IReadOnlyList<string>? originalDevices = null)
    {
        if (string.IsNullOrWhiteSpace(name) || !IsValid(index, devices) || !SameName(name, devices[index]))
            return false;
        // waveIn may truncate distinct names to the same 31 characters. Keep
        // the user's explicit index, but reject a change in matching indexes
        // between filling the Settings list and opening the test device.
        if (originalDevices == null) return true;
        IEnumerable<int> Matches(IReadOnlyList<string> list) =>
            Enumerable.Range(0, list.Count).Where(i => SameName(name, list[i]));
        return Matches(originalDevices).SequenceEqual(Matches(devices));
    }

    private static bool IsValid(int index, IReadOnlyList<string> devices) => index >= 0 && index < devices.Count;

    private static bool SameName(string a, string b) =>
        string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}
