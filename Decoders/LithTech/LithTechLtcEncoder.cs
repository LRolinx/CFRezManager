using System.IO;

namespace CFRezManager;

internal static class LithTechLtcEncoder
{
    public static byte[] Encode(byte[] source, bool crossFire)
    {
        using var output = new MemoryStream();
        output.Write(new byte[4]);
        int current = 0, used = 0;
        // Fields are most-significant bit first, packed from bit 0 of each byte.
        void Write(int value, int count)
        {
            while (count-- > 0)
            {
                current |= ((value >> count) & 1) << used++;
                if (used != 8) continue;
                output.WriteByte((byte)current);
                current = used = 0;
            }
        }

        // The window starts at slot 1. Slot 0 is reserved for the end marker.
        var latest = new int[65536];
        int Pair(int index) => source[index] << 8 | source[index + 1];
        for (int i = 0; i < source.Length;)
        {
            int position = i + 1 < source.Length ? latest[Pair(i)] : 0;
            int length = 1;
            if ((position & 4095) != 0 && i - (position - 1) < 4096)
            {
                length = 2;
                while (length < 17 && i + length < source.Length &&
                       source[position - 1 + length] == source[i + length])
                    length++;
            }

            if (length == 1)
                Write(256 | source[i], 9);
            else
                Write(((position & 4095) << 4) | (length - 2), 17);

            int end = i + length;
            for (; i < end; i++)
                if (i + 1 < source.Length) latest[Pair(i)] = i + 1;
        }
        Write(0, 17);
        if (used != 0) output.WriteByte((byte)current);
        byte[] result = output.ToArray();
        if (crossFire) CrossFireLtcDecoder.TransformCrossFirePayload(result);
        return result;
    }
}
