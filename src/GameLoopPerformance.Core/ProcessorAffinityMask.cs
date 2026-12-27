namespace GameLoopPerformance.Core;

public static class ProcessorAffinityMask
{
    public static ulong Select(int processorCount, ulong availableMask)
    {
        if (processorCount is < 1 or > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(processorCount), "İşlemci sayısı 1 ile 64 arasında olmalı.");
        }

        ulong selectedMask = 0;
        for (var bit = 0; bit < 64 && processorCount > 0; bit++)
        {
            var bitMask = 1UL << bit;
            if ((availableMask & bitMask) == 0)
            {
                continue;
            }

            selectedMask |= bitMask;
            processorCount--;
        }

        if (processorCount > 0)
        {
            throw new InvalidOperationException(
                "İşlemin kullanabildiği mantıksal işlemci sayısı seçilen değerden az.");
        }

        return selectedMask;
    }
}
