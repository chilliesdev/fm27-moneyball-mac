namespace AdvancedInvertedWingBack;

// Layout checked against game_plugin 27.2.1.2536568 ARM64. This produces a
// detached record only. It does not allocate an ID or change FM's role table.
public static class Fm27Attributes
{
    private const int Count = 69;
    private const int Boundaries = Count * 2 + 1;

    // Only for the raw averaging routine after its table lookup. Repeated
    // indices give 3:2:1 weights in a single positive mean. This layout is
    // unsuitable for enumeration, highlights, training or the role table.
    public static byte[] CreateScoringInput()
    {
        var input = new byte[Boundaries + 3];
        Array.Fill(input, byte.MaxValue, 0, Count);
        int used = 0;
        foreach (var attr in Role.Attributes)
        {
            if (attr.Fm27Id >= Count || attr.Weight is < 1 or > 3 || used + attr.Weight > Count)
                throw new InvalidOperationException($"Invalid FM27 weight or attribute ID for {attr.Name}");
            Array.Fill(input, attr.Fm27Id, Count + used, attr.Weight);
            used += attr.Weight;
        }
        Array.Fill(input, (byte)used, Boundaries, 3);
        return input;
    }

    // The third native group is inverse-scored. Do not place positive
    // secondary attributes there. Keep the full weights in Role.Attributes.
    public static byte[] CreateHighlightRecord()
    {
        var record = new byte[Boundaries + 3];
        Array.Fill(record, byte.MaxValue, 0, Count);
        int used = 0;
        for (int tier = 0; tier < 2; tier++)
        {
            foreach (var attr in Role.Attributes.Where(a => a.Weight == 3 - tier).OrderBy(a => a.Fm27Id))
            {
                if (attr.Fm27Id >= Count || record[attr.Fm27Id] != byte.MaxValue)
                    throw new InvalidOperationException($"Invalid FM27 attribute ID for {attr.Name}");
                record[attr.Fm27Id] = (byte)tier;
                record[Count + used++] = attr.Fm27Id;
            }
            record[Boundaries + tier] = (byte)used;
        }
        record[Boundaries + 2] = (byte)used;
        return record;
    }
}
