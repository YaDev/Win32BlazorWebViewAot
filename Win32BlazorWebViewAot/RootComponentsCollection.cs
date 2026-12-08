using Microsoft.AspNetCore.Components.Web;

namespace Win32BlazorWebViewAot;

/// <summary>
/// The root components of a <see cref="BlazorWebView"/>. Add to it before or after startup: changes made once the
/// view is running are applied live.
/// </summary>
public sealed class RootComponentsCollection
    : ObservableCollection<RootComponent>,
        IJSComponentConfiguration
{
    /// <summary>Configuration for components that JavaScript creates and removes.</summary>
    public JSComponentConfigurationStore JSComponents { get; } = new();

    /// <summary>Adds a component at <paramref name="selector"/>.</summary>
    public RootComponentsCollection Add<
        [DynamicallyAccessedMembers(
            DynamicallyAccessedMemberTypes.PublicProperties
                | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor
        )]
            TComponent
    >(string selector, IDictionary<string, object?>? parameters = null)
        where TComponent : IComponent
    {
        Add(new RootComponent(selector, typeof(TComponent), parameters));
        return this;
    }

    /// <summary>Adds <paramref name="item"/> once its selector is known to be free.</summary>
    protected override void InsertItem(int index, RootComponent item)
    {
        RequireUnusedSelector(item);
        base.InsertItem(index, item);
    }

    /// <summary>Replaces the entry at <paramref name="index"/> once no other entry is shown to own its selector.</summary>
    protected override void SetItem(int index, RootComponent item)
    {
        // Replacing the component that already mounts at this position keeps the selector in use, so it is allowed.
        RequireUnusedSelector(item, exceptAt: index);
        base.SetItem(index, item);
    }

    /// <summary>Rejects a selector another entry already owns; selectors differ only in case and padding.</summary>
    private void RequireUnusedSelector(RootComponent item, int? exceptAt = null)
    {
        ArgumentNullException.ThrowIfNull(item);

        for (var i = 0; i < Count; i++)
        {
            if (i == exceptAt)
            {
                continue;
            }

            var existing = this[i];
            if (
                string.Equals(
                    existing.Selector.Trim(),
                    item.Selector.Trim(),
                    StringComparison.OrdinalIgnoreCase
                )
            )
            {
                throw new ArgumentException(
                    $"A root component is already mounted at '{existing.Selector}', so another cannot be mounted at "
                        + $"'{item.Selector}'. One element takes one component.",
                    nameof(item)
                );
            }
        }
    }
}
