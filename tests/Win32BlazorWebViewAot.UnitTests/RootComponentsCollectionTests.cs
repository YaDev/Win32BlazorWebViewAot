using Microsoft.AspNetCore.Components;
using Win32BlazorWebViewAot;
using Xunit;

namespace Win32BlazorWebViewAot.UnitTests;

/// <summary>
/// Two root components at one selector mount twice into the same element, and removing that selector then names two
/// of them. Both halves of the rule are checked here: a selector is used once, compared trimmed and ignoring case
/// because CSS and the host page's markup do not distinguish either, and what gets mounted is a component. Anything
/// else fails inside the mount rather than at the line that named it.
/// </summary>
public sealed class RootComponentsCollectionTests
{
    [Fact]
    public void Add_SecondComponentAtTheSameSelector_IsRefused()
    {
        var components = new RootComponentsCollection { new("#app", typeof(FirstComponent)) };

        var exception = Assert.Throws<ArgumentException>(() =>
            components.Add(new("#app", typeof(SecondComponent)))
        );

        Assert.Contains("#app", exception.Message, StringComparison.Ordinal);

        // The parameter of InsertItem/SetItem that carried it.
        Assert.Equal("item", exception.ParamName);
    }

    [Fact]
    public void Add_SelectorDifferingOnlyInCase_IsTheSameSelector()
    {
        var components = new RootComponentsCollection { new("#App", typeof(FirstComponent)) };

        var exception = Assert.Throws<ArgumentException>(() =>
            components.Add(new("#app", typeof(SecondComponent)))
        );

        // Both spellings are named so the application can see which two mounts collided.
        Assert.Contains("#App", exception.Message, StringComparison.Ordinal);
        Assert.Contains("#app", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Add_SelectorDifferingOnlyByWhitespace_IsTheSameSelector()
    {
        var components = new RootComponentsCollection { new("#app ", typeof(FirstComponent)) };

        Assert.Throws<ArgumentException>(() =>
            components.Add(new("#app", typeof(SecondComponent)))
        );
    }

    [Fact]
    public void AddGeneric_SecondComponentAtTheSameSelector_IsRefused()
    {
        var components = new RootComponentsCollection();
        components.Add<FirstComponent>("#app");

        Assert.Throws<ArgumentException>(() => components.Add<SecondComponent>("#app"));

        // The refusal changed nothing: the first mount is still the one that will run.
        Assert.Single(components, component =>
            component.Selector == "#app" && component.ComponentType == typeof(FirstComponent)
        );
    }

    [Fact]
    public void Indexer_AssigningASelectorAnotherComponentHas_IsRefused()
    {
        var components = new RootComponentsCollection
        {
            new("#app", typeof(FirstComponent)),
            new("#sidebar", typeof(SecondComponent)),
        };

        Assert.Throws<ArgumentException>(() =>
            components[1] = new("#app", typeof(SecondComponent))
        );
    }

    [Fact]
    public void Indexer_ReplacingAComponentAtItsOwnSelector_IsAllowed()
    {
        var components = new RootComponentsCollection { new("#app", typeof(FirstComponent)) };

        // Swapping what mounts at a selector is how a running view changes; only a second component there is refused.
        components[0] = new("#app", typeof(SecondComponent));

        Assert.Equal(typeof(SecondComponent), Assert.Single(components).ComponentType);
    }

    [Fact]
    public void Add_DistinctSelectors_AreAllAccepted()
    {
        var components = new RootComponentsCollection
        {
            new("#app", typeof(FirstComponent)),
            new("#sidebar", typeof(SecondComponent)),
            new("#footer", typeof(FirstComponent)),
        };

        Assert.Equal(3, components.Count);
    }

    [Fact]
    public void RootComponent_TypeThatIsNotAComponent_IsRefused()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            new RootComponent("#app", typeof(string))
        );

        Assert.Contains(nameof(String), exception.Message, StringComparison.Ordinal);
        Assert.Equal("componentType", exception.ParamName);
    }

    [Fact]
    public void RootComponent_ComponentType_StillGuardsNull()
    {
        Assert.Throws<ArgumentNullException>(() => new RootComponent("#app", null!));
    }

    private sealed class FirstComponent : IComponent
    {
        public void Attach(RenderHandle renderHandle) { }

        public Task SetParametersAsync(ParameterView parameters) => Task.CompletedTask;
    }

    private sealed class SecondComponent : IComponent
    {
        public void Attach(RenderHandle renderHandle) { }

        public Task SetParametersAsync(ParameterView parameters) => Task.CompletedTask;
    }
}
