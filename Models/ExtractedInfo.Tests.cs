using System;
using System.Linq;
using System.Reflection;
using AwesomeAssertions;
using MessagePack;
using NUnit.Framework;

namespace Coflnet.Sky.PlayerState.Models;

public class ExtractedInfoTests
{
    /// <summary>
    /// Two properties sharing a MessagePack key silently overwrite each other in the persisted state
    /// (2026-10-02: LastTransferViewAt and LastKuudraTier were both added as Key 40 in parallel).
    /// </summary>
    [Test]
    public void MessagePackKeysAreUnique()
    {
        var duplicates = typeof(ExtractedInfo).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => (p.Name, Key: p.GetCustomAttribute<KeyAttribute>()?.IntKey))
            .Where(p => p.Key.HasValue)
            .GroupBy(p => p.Key.Value)
            .Where(g => g.Count() > 1)
            .Select(g => $"Key {g.Key}: {string.Join(", ", g.Select(p => p.Name))}");

        duplicates.Should().BeEmpty();
    }

    [Test]
    public void TransferViewAndKuudraTierSurviveARoundTrip()
    {
        var seenAt = new DateTime(2026, 10, 2, 10, 0, 0, DateTimeKind.Utc);
        var info = new ExtractedInfo
        {
            LastTransferViewAt = seenAt,
            LastKuudraTier = "Kuudra's Hollow (T5)",
            LastKuudraTierAt = seenAt.AddMinutes(-5),
            KuudraPendingRunSeconds = 312.5
        };

        var copy = MessagePackSerializer.Deserialize<ExtractedInfo>(MessagePackSerializer.Serialize(info));

        copy.LastTransferViewAt.Should().Be(seenAt);
        copy.LastKuudraTier.Should().Be("Kuudra's Hollow (T5)");
        copy.LastKuudraTierAt.Should().Be(seenAt.AddMinutes(-5));
        copy.KuudraPendingRunSeconds.Should().Be(312.5);
        new ExtractedInfo(info).KuudraPendingRunSeconds.Should().Be(312.5);
    }

    [Test]
    public void CraftViewSurvivesARoundTripAndCopy()
    {
        var seenAt = new DateTime(2026, 10, 2, 10, 0, 0, DateTimeKind.Utc);
        var info = new ExtractedInfo { LastCraftViewAt = seenAt, LastCraftIngredients = ["COMPOST", "GLOOMGOURD"], PeriodSplitPending = true };

        var copy = MessagePackSerializer.Deserialize<ExtractedInfo>(MessagePackSerializer.Serialize(info));

        copy.LastCraftViewAt.Should().Be(seenAt);
        copy.LastCraftIngredients.Should().Equal("COMPOST", "GLOOMGOURD");
        copy.PeriodSplitPending.Should().BeTrue();
        var constructed = new ExtractedInfo(info);
        constructed.LastCraftViewAt.Should().Be(seenAt);
        constructed.LastCraftIngredients.Should().Equal("COMPOST", "GLOOMGOURD");
        constructed.LastCraftIngredients.Should().NotBeSameAs(info.LastCraftIngredients);
        constructed.PeriodSplitPending.Should().BeTrue();
    }

    /// <summary>
    /// A persisted property missing from the copy constructor is silently dropped wherever the state is copied
    /// (SafariInventorySeen was). Covers the properties of scalar type; collections are checked by their own tests.
    /// </summary>
    [Test]
    public void CopyConstructor_CopiesEveryScalarPersistedProperty()
    {
        var source = new ExtractedInfo();
        var scalars = typeof(ExtractedInfo).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetCustomAttribute<KeyAttribute>() != null && p.CanWrite && p.GetIndexParameters().Length == 0)
            .Where(p => NonDefaultScalar(p.PropertyType) != null).ToList();
        foreach (var property in scalars)
            property.SetValue(source, NonDefaultScalar(property.PropertyType));

        var copy = new ExtractedInfo(source);

        var dropped = scalars.Where(p => !Equals(p.GetValue(copy), p.GetValue(source))).Select(p => p.Name);
        dropped.Should().BeEmpty("the copy constructor must copy every persisted property");
    }

    private static object NonDefaultScalar(Type type)
    {
        var inner = Nullable.GetUnderlyingType(type) ?? type;
        if (inner == typeof(bool)) return true;
        if (inner == typeof(int)) return 7;
        if (inner == typeof(long)) return 7L;
        if (inner == typeof(double)) return 7.5;
        if (inner == typeof(string)) return "x";
        if (inner == typeof(Guid)) return Guid.Parse("11111111-2222-3333-4444-555555555555");
        if (inner == typeof(DateTime)) return new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);
        if (inner.IsEnum) return Enum.GetValues(inner).Cast<object>().Last();
        return null;
    }
}
