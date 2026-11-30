namespace LensExamples.Gallery;

public interface ILabelled
{
    string Label { get; }
}

public interface IDisplayable
{
    DisplayPolicy Policy { get; }
    Area RequiredArea();
}

public enum DisplayPolicy { Permanent, Seasonal, DigitalOnly }
public enum LoanStatus : byte { Planned = 1, Approved = 2, Returned = 4 }

public delegate void ArtworkPublished(Artwork artwork);

public readonly record struct Area(decimal SquareMeters)
{
    public static Area operator +(Area left, Area right) => new(left.SquareMeters + right.SquareMeters);
}

public abstract class GalleryItem(string label) : ILabelled
{
    public const int MaxLabelLength = 120;
    private readonly string label = label;
    private protected int Revision { get; init; }
    internal Guid LocalId { get; } = Guid.NewGuid();
    public string Label => label;
    public string? Note { get; init; }
    protected internal string FormatLabel() => $"{label} [{Revision}]";
}

public abstract class Artwork(string label) : GalleryItem(label), IDisplayable
{
    public abstract DisplayPolicy Policy { get; }
    public event ArtworkPublished? Published;
    public void Publish() => Published?.Invoke(this);
    public abstract Area RequiredArea();
}

public sealed class Painting(string label, Area dimensions) : Artwork(label)
{
    public override DisplayPolicy Policy => DisplayPolicy.Permanent;
    public override Area RequiredArea() => dimensions;
}

public sealed class Projection(string label) : Artwork(label)
{
    public override DisplayPolicy Policy => DisplayPolicy.DigitalOnly;
    public override Area RequiredArea() => new(5);
}

public abstract class Loan(Artwork artwork) : GalleryItem(artwork.Label)
{
    public Artwork Artwork { get; } = artwork;
    public LoanStatus Status { get; protected set; } = LoanStatus.Planned;
    public abstract void Approve();
}

public sealed class LocalLoan(Artwork artwork) : Loan(artwork)
{
    public override void Approve() => Status = LoanStatus.Approved;
}

public sealed class TravelLoan(Artwork artwork) : Loan(artwork)
{
    public required string Venue { get; init; }
    public override void Approve() => Status = LoanStatus.Approved;
}

public sealed class GalleryShelf<T> where T : GalleryItem
{
    // The shelf owns storage slots; items remain independent inventory records.
    private readonly List<Slot> slots = [];
    public int Count => slots.Count;
    public T this[int item] => slots[item].Item;
    public void Add(T item) => slots.Add(new Slot(item));

    private sealed record Slot(T Item);
}

public static class GalleryLabels
{
    public static string CompactLabel(this ILabelled item) => item.Label.Trim();
}
