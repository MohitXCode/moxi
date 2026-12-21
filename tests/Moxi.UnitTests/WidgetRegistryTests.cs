using Moxi.Core.Widgets;
using Xunit;

namespace Moxi.UnitTests;

public sealed class WidgetRegistryTests
{
    private sealed record FakeWidget(string Id, string DisplayName, string Description, int DefaultOrder) : IMoxiWidget;

    [Fact]
    public void GetAll_OrdersByDefaultOrderThenDisplayName()
    {
        var registry = new WidgetRegistry(
        [
            new FakeWidget("z", "Zeta", "desc", 20),
            new FakeWidget("b", "Beta", "desc", 10),
            new FakeWidget("a", "Alpha", "desc", 10),
        ]);

        var ids = registry.GetAll().Select(static w => w.Id).ToArray();

        Assert.Equal(["a", "b", "z"], ids);
    }

    [Fact]
    public void Constructor_ThrowsOnDuplicateIdIgnoringCase()
    {
        var first = new FakeWidget("moxi.clock", "Clock", "desc", 10);
        var duplicate = new FakeWidget("MOXI.CLOCK", "Clock Duplicate", "desc", 20);

        Assert.Throws<InvalidOperationException>(() => new WidgetRegistry([first, duplicate]));
    }

    [Fact]
    public void FindById_ReturnsMatchingWidgetIgnoringCase()
    {
        var clock = new FakeWidget("moxi.clock", "Clock", "desc", 10);
        var registry = new WidgetRegistry([clock]);

        var result = registry.FindById("MOXI.CLOCK");

        Assert.Same(clock, result);
        Assert.Null(registry.FindById("moxi.missing"));
    }
}
