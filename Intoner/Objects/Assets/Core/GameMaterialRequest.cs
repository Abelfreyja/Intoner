using Intoner.Objects.Resources;

namespace Intoner.Objects.Assets;

internal readonly record struct GameMaterialRequest
{
    private GameMaterialRequest(string modelPath, string name)
        => (ModelPath, Name) = (modelPath, name);

    public string ModelPath { get; }
    public string Name { get; }

    public static GameMaterialRequest? Create(string modelPath, string materialName)
    {
        modelPath = ObjectResolvedPath.FromGamePath(modelPath).Path;
        materialName = ObjectResolvedPath.FromGamePath(materialName).Path;
        if (!GameAssetPathRules.IsFileKind(modelPath, GameAssetFileKind.Mdl) || materialName.Length == 0)
        {
            return null;
        }

        if (!GameAssetPathRules.IsFileKind(materialName, GameAssetFileKind.Mtrl))
        {
            materialName = ObjectResolvedPath.FromGamePath(materialName + ".mtrl").Path;
        }

        return materialName.Length > 0 ? new(modelPath, materialName) : null;
    }

    public bool Equals(GameMaterialRequest other)
        => StringComparer.OrdinalIgnoreCase.Equals(ModelPath, other.ModelPath)
        && StringComparer.OrdinalIgnoreCase.Equals(Name, other.Name);

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(ModelPath, StringComparer.OrdinalIgnoreCase);
        hash.Add(Name, StringComparer.OrdinalIgnoreCase);
        return hash.ToHashCode();
    }

    public (string Path, bool Exists) Resolve(Func<string, bool> fileExists)
    {
        string materialName = Name;
        bool exists = fileExists(materialName);

        if (exists || materialName.Contains('/', StringComparison.Ordinal))
        {
            return (materialName, exists);
        }

        string directory = GetGameDirectory(ModelPath);
        string parent = GetGameDirectory(directory);
        string materialDirectory = parent.Length == 0 ? "material" : $"{parent}/material";
        string? firstCandidate = null;

        if (TryDirectory(directory, out string match) || TryDirectory(parent, out match)
         || (!StringComparer.OrdinalIgnoreCase.Equals(materialDirectory, directory) && TryDirectory(materialDirectory, out match)))
        {
            return (match, true);
        }

        return (firstCandidate ?? materialName, false);

        bool TryDirectory(string folder, out string candidate)
        {
            candidate = string.IsNullOrWhiteSpace(folder)
                ? string.Empty : ObjectResolvedPath.FromGamePath($"{folder}/{materialName}").Path;

            if (candidate.Length == 0)
            {
                return false;
            }

            firstCandidate ??= candidate;
            return fileExists(candidate);
        }
    }

    private static string GetGameDirectory(string path)
    {
        int separator = path.LastIndexOf('/');
        return separator < 0 ? string.Empty : path[..separator];
    }
}
