using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace cMdViewer.Tests;

/// <summary>WPF's Grid keeps the definitions it last laid out in scratch arrays that surviving grids share, which pins the tab of a grid that has since closed; this empties them.</summary>
internal static class LifetimeLayoutScratch
{
    private const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags StaticFields = BindingFlags.Static | BindingFlags.NonPublic;
    private const string ExtendedDataName = "_data";
    private const string ScratchName = "TempDefinitions";
    private const string SharedScratchSlotName = "s_tempDefinitionsDataSlot";

    /// <summary>Empties the scratch array every grid on this thread shares, and the ones cached by grids in the presentation sources, popups that are closed included; call it on the UI thread between layout passes.</summary>
    public static void Clear()
    {
        var extendedData = typeof(Grid).GetField(ExtendedDataName, InstanceFields)
            ?? throw new InvalidOperationException($"WPF's Grid no longer has a '{ExtendedDataName}' field, so its layout scratch cannot be emptied.");
        var scratch = extendedData.FieldType.GetField(ScratchName, InstanceFields)
            ?? throw new InvalidOperationException($"WPF's Grid no longer has a '{ScratchName}' scratch array, so it cannot be emptied.");

        ClearSharedScratch();

        var visited = new HashSet<DependencyObject>();
        var pending = new Stack<DependencyObject>();
        foreach (PresentationSource source in PresentationSource.CurrentSources)
        {
            if (source.RootVisual is { } root)
            {
                pending.Push(root);
            }
        }

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!visited.Add(current))
            {
                continue;
            }

            if (current is Grid grid && extendedData.GetValue(grid) is { } data && scratch.GetValue(data) is Array definitions)
            {
                Array.Clear(definitions);
            }

            PushChildren(current, pending);
        }
    }

    // Windows that were never closed properly still hold this array through their grids, so it is emptied where they get it from.
    private static void ClearSharedScratch()
    {
        var slotField = typeof(Grid).GetField(SharedScratchSlotName, StaticFields)
            ?? throw new InvalidOperationException($"WPF's Grid no longer has a '{SharedScratchSlotName}' slot, so its shared layout scratch cannot be emptied.");
        if (Thread.GetData((LocalDataStoreSlot)slotField.GetValue(null)!) is WeakReference { Target: Array shared })
        {
            Array.Clear(shared);
        }
    }

    // The find box of a tab sits in a popup that is not in any visual tree while closed, so the logical tree is walked as well.
    private static void PushChildren(DependencyObject parent, Stack<DependencyObject> pending)
    {
        if (parent is Visual or Visual3D)
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                pending.Push(VisualTreeHelper.GetChild(parent, index));
            }
        }

        foreach (var child in LogicalTreeHelper.GetChildren(parent))
        {
            if (child is DependencyObject dependencyObject)
            {
                pending.Push(dependencyObject);
            }
        }
    }
}
