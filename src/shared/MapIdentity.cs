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
