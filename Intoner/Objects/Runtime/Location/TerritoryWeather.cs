using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using Intoner.Objects.Assets;
using Lumina.Data;
using System.Collections.Immutable;
using WeatherRate = Lumina.Excel.Sheets.WeatherRate;

namespace Intoner.Scene;

internal enum WeatherLoadState
{
    Ready,
    Loading,
    Failed,
}

internal sealed record TerritoryWeather(ImmutableArray<byte> Ids, int NaturalCount)
{
    public static readonly TerritoryWeather Empty = new([], 0);

    public long? RetryAt { get; init; }
    public bool ShouldRetry => RetryAt is long at && Environment.TickCount64 >= at;

    public bool Supports(byte id) => Ids.Contains(id);
    public bool IsNatural(byte id) => Ids.AsSpan(0, NaturalCount).Contains(id);

    public byte? InitialWeather(byte? live)
    {
        if (live is byte id && Supports(id))
            return id;

        return Ids.IsEmpty ? null : Ids[0];
    }

    /// <summary> checks whether the weather is regular in every territory and returns null if any territory does not support it </summary>
    public static bool? IsRegularInAll(byte id, ReadOnlySpan<TerritoryWeather> territories)
    {
        bool regular = true;
        foreach (var territory in territories)
        {
            int index = territory.Ids.IndexOf(id);

            if (index < 0)
                return null;

            regular &= index < territory.NaturalCount;
        }

        return regular;
    }

    public static async Task<TerritoryWeather> LoadAsync(IDataManager data, string path, WeatherRate rate, CancellationToken token)
    {
        var layout = await data.GetFileAsync<FileResource>(path, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var (root, slots) = ReadScene(layout.Data, path, token);
        if (root.Length == 0 || slots.Length == 0)
            return Empty;

        var file = await data.GetFileAsync<FileResource>(root, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        ReadOnlySpan<byte> supported = new EnvironmentFileReader(file.Data, root).GetWeatherIds(slots).AsSpan();
        var ids = ImmutableArray.CreateBuilder<byte>(supported.Length);
        for (int i = 0; i < rate.Weather.Count; ++i)
        {
            uint id = rate.Weather[i].RowId;
            if (rate.Rate[i] > 0 && id <= byte.MaxValue && supported.Contains((byte)id) && !ids.Contains((byte)id))
                ids.Add((byte)id);
        }

        int naturalCount = ids.Count;
        foreach (byte id in supported)
        {
            if (!ids.Contains(id))
                ids.Add(id);
        }

        return new(ids.DrainToImmutable(), naturalCount);
    }

    private static (string Root, byte[] Slots) ReadScene(ReadOnlySpan<byte> data, string path, CancellationToken token)
    {
        string root = string.Empty;
        byte[] slots = [];
        LayoutFileReader.SectionReader sections = new(new(data, path), token);
        while (sections.TryRead(LayoutFileReader.SceneSection, out LayoutFileReader reader))
        {
            var scene = reader.Read<FileSceneHeader>(0);
            var spaces = reader.ReadEnvironmentSpaces(scene, out int start);
            for (int i = 0; i < spaces.Length; ++i)
            {
                if (spaces[i].Slot != 0)
                    continue;

                root = reader.ReadEnvironmentPath(start, i, spaces[i]);
                slots = reader.ReadWeatherSlots(scene);
                break;
            }
        }

        return (root, slots);
    }
}
