using System;
using System.IO;

// Build-time conversion for the SHA-256 pinned Fun-ASR-Nano encoder only.
// ONNX Runtime's U8xS8 dot products may saturate on AVX2 without VNNI.
// Shift both weights and zero points by 128. U8xU8 preserves (q - zero)
// without changing the scales, tensor dimensions, model size or graph.
public static class EncoderCompatibility
{
    // The pinned ModelProto contains only varints, fixed fields and byte strings.
    private static int Varint(byte[] data, ref int pos, int end)
    {
        int value = 0;
        for (int shift = 0; shift <= 28 && pos < end; shift += 7)
        {
            int b = data[pos++];
            value |= (b & 127) << shift;
            if (b < 128 && value >= 0) return value;
        }
        throw new InvalidDataException("Invalid ONNX varint.");
    }

    private static int Field(byte[] data, ref int pos, int end, out int start)
    {
        int tag = Varint(data, ref pos, end);
        start = pos;
        switch (tag & 7)
        {
            case 0: Varint(data, ref pos, end); break;
            case 1: pos += 8; break;
            case 2:
                int length = Varint(data, ref pos, end);
                start = pos;
                pos = checked(pos + length);
                break;
            case 5: pos += 4; break;
            default: throw new InvalidDataException("Unsupported ONNX wire type.");
        }
        if (pos > end) throw new InvalidDataException("Truncated ONNX field.");
        return tag;
    }

    public static void ConvertFile(string source, string destination)
    {
        byte[] data = File.ReadAllBytes(source);
        int weights = 0, zeros = 0;
        for (int pos = 0; pos < data.Length;)
        {
            int graph;
            if (Field(data, ref pos, data.Length, out graph) != 58) continue; // ModelProto.graph
            while (graph < pos)
            {
                int tensor;
                if (Field(data, ref graph, pos, out tensor) != 42) continue; // GraphProto.initializer
                int type = -1, payload = -1, limit = -1, packed = -1;
                while (tensor < graph)
                {
                    int tagOffset = tensor, start;
                    int tag = Field(data, ref tensor, graph, out start);
                    if (tag == 16) type = start; // TensorProto.data_type
                    if (tag == 42 || tag == 74) // packed int32_data or raw_data
                    {
                        payload = start;
                        limit = tensor;
                        if (tag == 42) packed = tagOffset;
                    }
                }
                if (type < 0 || data[type] != 3) continue; // INT8
                if (payload < 0) throw new InvalidDataException("Missing INT8 tensor data.");
                if (packed >= 0)
                {
                    // Packed zero varints occupy exactly one byte each. Store the
                    // shifted values as raw UINT8 bytes, preserving field length.
                    for (int j = payload; j < limit; j++)
                        if (data[j] != 0) throw new InvalidDataException("Expected symmetric zero points.");
                    data[packed] = 74;
                    zeros++;
                }
                else weights++;
                data[type] = 2; // UINT8
                for (int j = payload; j < limit; j++) data[j] ^= 128;
            }
        }
        if (weights != 292 || zeros != 292) throw new InvalidDataException("Unexpected encoder layout.");
        File.WriteAllBytes(destination, data);
    }
}
