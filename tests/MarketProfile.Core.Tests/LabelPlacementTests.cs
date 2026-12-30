namespace MarketProfile.Core.Tests;

/// <summary>Omijanie zajętych miejsc przez opisy linii na wykresie.</summary>
public sealed class LabelPlacementTests
{
    // Opis 100 × 15 px przy prawej krawędzi wykresu szerokości 1000 px.
    private static double Right(params LabelBox[] occupied) =>
        LabelPlacement.FindLeft(occupied, 200, 215, 100, preferred: 892, moveLeft: true, min: 0, max: 1000);

    [Fact]
    public void Free_StaysAtEdge()
    {
        Assert.Equal(892, Right());
        Assert.Equal(892, Right(new LabelBox(900, 100, 992, 115))); // inna wysokość
        Assert.Equal(892, Right(new LabelBox(900, 185, 992, 200))); // styka się od góry
        Assert.Equal(892, Right(new LabelBox(700, 200, 800, 215))); // dalej od krawędzi
    }

    [Fact]
    public void Collision_MovesNextToIt() => Assert.Equal(850 - LabelPlacement.Gap - 100, Right(new LabelBox(850, 205, 992, 220)));

    [Fact]
    public void SeveralCollisions_MovesPastAll_InAnyOrder()
    {
        LabelBox near = new(850, 205, 992, 220), far = new(700, 195, 800, 210);

        Assert.Equal(700 - LabelPlacement.Gap - 100, Right(near, far));
        Assert.Equal(700 - LabelPlacement.Gap - 100, Right(far, near));
    }

    [Fact]
    public void NoRoom_StaysAtEdge() => Assert.Equal(892, Right(new LabelBox(50, 200, 992, 215)));

    [Fact]
    public void LeftEdge_MovesRight() =>
        Assert.Equal(120 + LabelPlacement.Gap,
            LabelPlacement.FindLeft([new LabelBox(8, 200, 120, 215)], 200, 215, 100, preferred: 8, moveLeft: false, min: 0, max: 1000));
}
