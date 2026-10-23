// BEGIN LOCAL MAP IDENTITY (generated; edit src/shared/MapIdentity.cs)
// Local save/scene identity and durable quarantine. No entity lookup is allowed before binding.
private static class MapIdentity
{
    public static string Current(System.DateTime created, int seed, int size, string wipe)
    {
        if (created == default(System.DateTime) || size <= 0 || string.IsNullOrEmpty(wipe))
            throw new System.InvalidOperationException("Current save identity unavailable");
        return wipe + ":" + created.ToUniversalTime().ToString("o", System.Globalization.CultureInfo.InvariantCulture) + ":" +
            seed.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + size.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
    // Startup binding only: Rust saves its birth time as Epoch integer seconds.
    // Keep Current raw precision for live work/cleanup fences; never use this for a running plan.
    public static bool SameSave(string left, string right)
    {
        return Parse(left, out var leftWipe, out var leftCreated, out var leftSeed, out var leftSize) &&
            Parse(right, out var rightWipe, out var rightCreated, out var rightSeed, out var rightSize) &&
            string.Equals(leftWipe, rightWipe, System.StringComparison.Ordinal) && leftSeed == rightSeed && leftSize == rightSize &&
            leftCreated.Ticks / System.TimeSpan.TicksPerSecond == rightCreated.Ticks / System.TimeSpan.TicksPerSecond;
    }
    private static bool Parse(string value, out string wipe, out System.DateTime created, out int seed, out int size)
    {
        wipe = null; created = default(System.DateTime); seed = size = 0;
        if (string.IsNullOrEmpty(value) || value != value.Trim()) return false;
        int first = value.IndexOf(':'), last = value.LastIndexOf(':');
        if (first <= 0 || last <= first) return false;
        int beforeSize = value.LastIndexOf(':', last - 1);
        if (beforeSize <= first) return false;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        string birth = value.Substring(first + 1, beforeSize - first - 1);
        string rawSeed = value.Substring(beforeSize + 1, last - beforeSize - 1), rawSize = value.Substring(last + 1);
        if (!System.DateTime.TryParseExact(birth, "o", culture, System.Globalization.DateTimeStyles.RoundtripKind, out created) ||
            created == default(System.DateTime) || created.Kind != System.DateTimeKind.Utc || created.ToString("o", culture) != birth ||
            !int.TryParse(rawSeed, System.Globalization.NumberStyles.Integer, culture, out seed) || seed.ToString(culture) != rawSeed ||
            !int.TryParse(rawSize, System.Globalization.NumberStyles.Integer, culture, out size) || size <= 0 || size.ToString(culture) != rawSize) return false;
        wipe = value.Substring(0, first);
        return true;
    }
    public static void Archive(string statePath, object state)
    {
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(statePath));
        string path = statePath + ".map-review-" + System.Guid.NewGuid().ToString("N") + ".json";
        using (var stream = new System.IO.FileStream(path, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, System.IO.FileShare.None))
        using (var writer = new System.IO.StreamWriter(stream))
        {
            writer.Write(Newtonsoft.Json.JsonConvert.SerializeObject(state)); writer.Flush(); stream.Flush(true);
        }
    }
}
// END LOCAL MAP IDENTITY
