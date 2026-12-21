using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;
using Intoner.Objects.Api;
using Intoner.Objects.Assets;
using Intoner.Scene;

namespace Intoner.Objects.UI.Components;

internal sealed class EnvironmentTexturePicker(IObjectAssetFiles files, ITextureProvider textures)
{
    private sealed class Choice(int id, string? path)
    {
        public readonly int Id = id;
        public readonly string Label = path is null ? "None" : Path.GetFileNameWithoutExtension(path);
        private ISharedImmediateTexture? _image;

        public EditorImage? GetImage(ITextureProvider provider)
        {
            if (path is null)
                return null;

            _image ??= provider.GetFromGame(path);
            return new EditorImage(_image.TryGetWrap(out var wrap, out _) ? wrap : null, Label);
        }
    }

    private static readonly Choice None = new(0, null);
    private readonly Dictionary<(EnvironmentProperty, int), Choice> _choices = [];
    private readonly Dictionary<EnvironmentProperty, Choice[]> _available = [];
    private readonly EditorChoiceCombo<Choice> _combo = new(static choice => choice.Label, choice => choice.GetImage(textures),
        search: new("textureSearch", "Search textures", ClearOnOpen: true)) { EmptyText = "No matching textures" };

    public int? Draw(EnvironmentField field, int? selected)
    {
        Choice? current = selected.HasValue ? GetChoice(field, selected.Value) : null;
        return _combo.Draw("##texture", current, field.Description, (Picker: this, Field: field),
            static source => source.Picker.GetAvailable(source.Field))?.Id;
    }

    public string GetLabel(EnvironmentField field, int id) => GetChoice(field, id).Label;

    private Choice GetChoice(EnvironmentField field, int id, string? path = null)
    {
        if (id == 0)
            return None;

        if (!_choices.TryGetValue((field.Id, id), out var choice))
            _choices[(field.Id, id)] = choice = new(id, path ?? field.TexturePath(id));

        return choice;
    }

    private Choice[] GetAvailable(EnvironmentField field)
    {
        if (_available.TryGetValue(field.Id, out var choices))
            return choices;

        List<Choice> available = [None];
        for (int id = 1; id <= (int)field.Max; ++id)
        {
            if (!field.AcceptsTexture(id))
                continue;

            string path = field.TexturePath(id);
            if (files.FileExists(path))
                available.Add(GetChoice(field, id, path));
        }

        return _available[field.Id] = [.. available];
    }
}
