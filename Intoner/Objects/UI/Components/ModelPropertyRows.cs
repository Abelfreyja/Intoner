using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using System.Numerics;

namespace Intoner.Objects.UI.Components;

internal readonly record struct ModelProperty<TModel, TValue>(
    string Label, string EditId, string HistoryTitle, Func<TModel, TValue> Read,
    Func<TModel, TValue, TModel> Write, Func<TValue, string>? IndividualHistoryTitle = null)
    where TModel : ObjectData
{
    public ObjectSnapshot WithValue(ObjectSnapshot item, TValue value)
    {
        TModel model = (TModel)item.Model;
        return EqualityComparer<TValue>.Default.Equals(Read(model), value) ? item : item with { Model = Write(model, value) };
    }
}

internal readonly record struct ModelScalarProperty<TModel>(
    ModelProperty<TModel, float> Property, float Min, float Max, float Speed = 0f, string Format = "%.3f",
    Func<TModel, bool>? Applies = null)
    where TModel : ObjectData;

internal readonly record struct ModelColorProperty<TModel>(ModelProperty<TModel, Vector4> Property, bool Alpha = false, float MaxComponent = 1f,
    string? SubsetLabel = null)
    where TModel : ObjectData;

/// <summary> draws the common appearance controls for a model or a selection of models </summary>
internal interface IModelPropertyRows<TModel> where TModel : ObjectData
{
    /// <summary> draws a checkbox </summary>
    void Toggle(ModelProperty<TModel, bool> property);
    /// <summary> draws an enum selector </summary>
    void Choice<TValue>(ModelProperty<TModel, TValue> property) where TValue : struct, Enum;
    /// <summary> draws the numeric field for applicable models </summary>
    void Scalar(ModelScalarProperty<TModel> row);
    /// <summary> edits a whole-second interval for enabled models and disables the field when none qualify </summary>
    void IntervalSeconds(ModelProperty<TModel, int> property, int min, int max, Func<TModel, bool> enabled);
    /// <summary> draws the color channels and palette </summary>
    void Color(ModelColorProperty<TModel> row);
}

/// <summary> edits the current model in place and reports changes to its caller </summary>
internal readonly ref struct ModelPropertyEditor<TModel>(ref TModel model, EditorColorField colors,
    Action<string, string, TModel, bool>? onChanged = null) : IModelPropertyRows<TModel> where TModel : ObjectData
{
    private readonly ref TModel _model = ref model;
    public TModel Model => _model;

    public void Apply<TValue>(ModelProperty<TModel, TValue> property, TValue value, bool immediate = false, uint controlId = 0)
    {
        _model = property.Write(_model, value);
        onChanged?.Invoke(controlId == 0 ? property.EditId : $"{property.EditId}:{controlId}",
            property.IndividualHistoryTitle?.Invoke(value) ?? property.HistoryTitle, _model, immediate);
    }

    public void Path(ModelProperty<TModel, string> property)
    {
        string path = property.Read(_model);
        if (EditorPropertyTable.InputText(property.EditId, property.Label, ref path, 512))
            Apply(property, path);
    }

    public void Toggle(ModelProperty<TModel, bool> property)
    {
        bool value = property.Read(_model);
        if (EditorPropertyTable.Checkbox(property.EditId, property.Label, ref value))
            Apply(property, value, immediate: true);
    }

    public void Choice<TValue>(ModelProperty<TModel, TValue> property) where TValue : struct, Enum
    {
        TValue value = property.Read(_model);
        if (EditorPropertyTable.EnumRow(property.EditId, property.Label, ref value))
            Apply(property, value, immediate: true);
    }

    public void Scalar(ModelScalarProperty<TModel> row)
    {
        if (row.Applies?.Invoke(_model) == false)
            return;

        var property = row.Property;
        float value = property.Read(_model);

        if (EditorPropertyTable.FloatRow(property.EditId, property.Label, ref value, row.Min, row.Max, row.Format, row.Speed))
            Apply(property, value);
    }

    public void IntervalSeconds(ModelProperty<TModel, int> property, int min, int max, Func<TModel, bool> enabled)
    {
        using var disabled = ImRaii.Disabled(!enabled(_model));
        EditorPropertyTable.NextRow(property.Label);
        int value = property.Read(_model);

        if (EditorFieldFrame.FinishInput(ImGui.DragInt($"##{property.EditId}", ref value, 0.1f, min, max, "%d seconds")))
            Apply(property, value);
    }

    public void Color(ModelColorProperty<TModel> row)
    {
        var property = row.Property;
        Vector4 value = property.Read(_model);
        if (colors.Draw(property.EditId, property.Label, ref value, out uint pickerEditId, row.Alpha, row.MaxComponent))
            Apply(property, value, controlId: pickerEditId);
    }
}

/// <summary> edits applicable snapshots together and records each field change as one batch </summary>
internal sealed class SelectionModelRows<TModel>(InspectorSelection<ObjectSnapshot> selection, SelectionPropertyRows<ObjectSnapshot> rows, int? total = null) : IModelPropertyRows<TModel>
    where TModel : ObjectData
{
    private readonly int _total = total ?? selection.Items.Count;
    public EditorPropertyLabel Label(string name, string? subsetName = null)
        => Count == _total ? new(name) : new(subsetName ?? name, Selection.Items, _total, First.Kind);

    private InspectorSelection<ObjectSnapshot> Selection { get; } = selection;
    private int Count => Selection.Items.Count;
    public TModel First => (TModel)Selection.Items[0].Model;

    public SelectionModelRows<TModel>? Matching(Func<ObjectSnapshot, bool> predicate)
        => WithTargets(Selection.Matching(predicate));

    public SelectionModelRows<TModel>? Matching<TState>(TState state, Func<ObjectSnapshot, TState, bool> predicate)
        => WithTargets(Selection.Matching(state, predicate));

    public SelectionModelRows<TModel>? MatchingModels(Func<TModel, bool> predicate)
        => Matching(predicate, static (item, test) => test((TModel)item.Model));

    private SelectionModelRows<TModel>? WithTargets(InspectorSelection<ObjectSnapshot>? targets)
    {
        if (targets is null)
            return null;

        return ReferenceEquals(targets, Selection) ? this : new(targets, rows, _total);
    }

    public ImRaii.IdDisposable PushSubsetId()
    {
        if (Count == _total)
            return ImRaii.PushId(0, false);

        HashCode hash = new();
        foreach (ObjectSnapshot item in Selection.Items)
            hash.Add(item.Id);

        return ImRaii.PushId(hash.ToHashCode());
    }

    public bool TryGet<TValue>(Func<TModel, TValue> read, out TValue value, IEqualityComparer<TValue>? comparer = null)
        => Selection.TryGet(item => read((TModel)item.Model), out value, comparer);

    public void Apply<TValue>(ModelProperty<TModel, TValue> property, TValue value)
        => Selection.Apply(property.HistoryTitle, item => property.WithValue(item, value));

    public void AssetPath(ModelProperty<TModel, string> property, ObjectRootPathKind kind)
    {
        rows.Text(Label(property.Label), Selection, item => property.Read((TModel)item.Model) ?? string.Empty, input =>
        {
            string path = ObjectResolvedPath.FromGamePath(input).Path;
            bool valid = path.Length == 0
                ? kind is (ObjectRootPathKind.Vfx or ObjectRootPathKind.LightProjection) && string.IsNullOrWhiteSpace(input)
                : ObjectPathResolver.IsValidRootPath(kind, path);

            if (valid)
            {
                Apply(property, path);
            }
        });
    }

    public void Toggle(ModelProperty<TModel, bool> property)
    {
        using ImRaii.IdDisposable targets = PushSubsetId();
        SelectionPropertyRows<ObjectSnapshot>.Toggle(Label(property.Label), Selection,
            item => property.Read((TModel)item.Model), value => Apply(property, value));
    }

    public void Scalar(ModelScalarProperty<TModel> row)
    {
        var targets = row.Applies is { } applies ? MatchingModels(applies) : this;
        if (targets is not null)
            rows.Slider(targets.Label(row.Property.Label), targets.Selection, item => row.Property.Read((TModel)item.Model),
                value => targets.Apply(row.Property, value), row.Min, row.Max, row.Format);
    }

    public void IntervalSeconds(ModelProperty<TModel, int> property, int min, int max, Func<TModel, bool> enabled)
    {
        var matching = MatchingModels(enabled);
        using var disabled = ImRaii.Disabled(matching is null);
        var targets = matching ?? this;
        rows.Slider(targets.Label(property.Label), targets.Selection, item => property.Read((TModel)item.Model),
            value => targets.Apply(property, (int)MathF.Round(value)), min, max, "%.0f");
    }

    public void Color(ModelColorProperty<TModel> row)
    {
        var property = row.Property;
        rows.Color(Label(property.Label, row.SubsetLabel), Selection, item => property.Read((TModel)item.Model),
            (item, value) => property.WithValue(item, value), row.Alpha, row.MaxComponent);
    }

    public void Choice<TValue>(ModelProperty<TModel, TValue> property)
        where TValue : struct, Enum
    {
        bool shared = TryGet(property.Read, out TValue value);

        if (EditorPropertyTable.EnumRow(property.EditId, Label(property.Label), ref value, mixed: !shared))
        {
            Apply(property, value);
        }
    }
}
