using System.Text;

namespace OccludeSolver.Util;

internal static class SeedAssetsExtractor
{
    private const string NormalKind = "normal";
    private const string EasyKind = "easy";
    private const string TutorialKind = "tutorial";

    // Odin serializer binary entry tags.
    private const byte NamedStartOfReferenceNode = 1;
    private const byte UnnamedStartOfReferenceNode = 2;
    private const byte NamedStartOfStructNode = 3;
    private const byte UnnamedStartOfStructNode = 4;
    private const byte EndOfNode = 5;
    private const byte StartOfArray = 6;
    private const byte EndOfArray = 7;
    private const byte PrimitiveArray = 8;
    private const byte NamedInternalReference = 9;
    private const byte UnnamedInternalReference = 10;
    private const byte NamedExternalIndexReference = 11;
    private const byte UnnamedExternalIndexReference = 12;
    private const byte NamedExternalGuidReference = 13;
    private const byte UnnamedExternalGuidReference = 14;
    private const byte NamedSByte = 15;
    private const byte UnnamedSByte = 16;
    private const byte NamedByte = 17;
    private const byte UnnamedByte = 18;
    private const byte NamedShort = 19;
    private const byte UnnamedShort = 20;
    private const byte NamedUShort = 21;
    private const byte UnnamedUShort = 22;
    private const byte NamedInt = 23;
    private const byte UnnamedInt = 24;
    private const byte NamedUInt = 25;
    private const byte UnnamedUInt = 26;
    private const byte NamedLong = 27;
    private const byte UnnamedLong = 28;
    private const byte NamedULong = 29;
    private const byte UnnamedULong = 30;
    private const byte NamedFloat = 31;
    private const byte UnnamedFloat = 32;
    private const byte NamedDouble = 33;
    private const byte UnnamedDouble = 34;
    private const byte NamedDecimal = 35;
    private const byte UnnamedDecimal = 36;
    private const byte NamedChar = 37;
    private const byte UnnamedChar = 38;
    private const byte NamedString = 39;
    private const byte UnnamedString = 40;
    private const byte NamedGuid = 41;
    private const byte UnnamedGuid = 42;
    private const byte NamedBool = 43;
    private const byte UnnamedBool = 44;
    private const byte NamedNull = 45;
    private const byte UnnamedNull = 46;
    private const byte TypeName = 47;
    private const byte TypeId = 48;
    private const byte NamedExternalStringReference = 50;
    private const byte UnnamedExternalStringReference = 51;

    internal readonly record struct ApprovedSeed(int Seed, string Kind);

    internal static List<ApprovedSeed> ExtractApprovedSeeds(string resourcesAssetsPath)
    {
        byte[] data = File.ReadAllBytes(resourcesAssetsPath);
        int tutorialSeed = ReadTutorialSeed(data);
        List<ApprovedSeed> result = [];
        ExtractDictionary(data, "seeds", NormalKind, tutorialSeed, result);
        ExtractDictionary(data, "easySeeds", EasyKind, tutorialSeed, result);
        return result;
    }

    private static void ExtractDictionary(byte[] data, string memberName, string kind, int tutorialSeed, List<ApprovedSeed> output)
    {
        int start = FindNamedReferenceRoot(data, memberName);
        if (start < 0)
        {
            throw new ApplicationException($"Could not find Odin root '{memberName}' in resources.assets");
        }

        OdinReader reader = new(data, start);
        reader.Expect(NamedStartOfReferenceNode);
        string actualName = reader.ReadStringFast();
        if (actualName != memberName)
        {
            throw new ApplicationException($"Expected Odin root '{memberName}', got '{actualName}'");
        }

        reader.ReadType();
        reader.ReadInt32();

        while (true)
        {
            byte tag = reader.ReadByte();
            if (tag == StartOfArray)
            {
                break;
            }

            reader.SkipEntry(tag);
        }

        long count = reader.ReadInt64();
        for (long i = 0; i < count; i++)
        {
            byte tag = reader.ReadByte();
            if (tag == EndOfArray)
            {
                break;
            }

            int seed = reader.ReadDictionaryPairSeed(tag);
            output.Add(new(seed, seed == tutorialSeed ? TutorialKind : kind));
        }
    }

    private static int FindNamedReferenceRoot(byte[] data, string memberName)
    {
        int offset = FindNamedReferenceRoot(data, memberName, utf16: true);
        return offset >= 0 ? offset : FindNamedReferenceRoot(data, memberName, utf16: false);
    }

    private static int FindNamedReferenceRoot(byte[] data, string memberName, bool utf16)
    {
        byte[] nameBytes = utf16 ? Encoding.Unicode.GetBytes(memberName) : Encoding.Latin1.GetBytes(memberName);
        byte[] signature = new byte[1 + 1 + sizeof(int) + nameBytes.Length];
        signature[0] = NamedStartOfReferenceNode;
        signature[1] = (byte)(utf16 ? 1 : 0);
        BitConverter.GetBytes(memberName.Length).CopyTo(signature, 2);
        nameBytes.CopyTo(signature, 1 + 1 + sizeof(int));
        return data.AsSpan().IndexOf(signature);
    }

    private static int ReadTutorialSeed(byte[] data)
    {
        ReadOnlySpan<byte> tutorialName = "Tutorial"u8;
        ReadOnlySpan<byte> tutorialId = "tutorial"u8;
        int offset = 4;
        while (offset <= data.Length - tutorialName.Length)
        {
            int relativeIndex = data.AsSpan(offset).IndexOf(tutorialName);
            if (relativeIndex < 0)
            {
                break;
            }

            int nameOffset = offset + relativeIndex;
            if (BitConverter.ToInt32(data, nameOffset - sizeof(int)) == tutorialName.Length)
            {
                int idLengthOffset = Align4(nameOffset + tutorialName.Length);
                if (idLengthOffset + sizeof(int) <= data.Length &&
                    BitConverter.ToInt32(data, idLengthOffset) == tutorialId.Length &&
                    data.AsSpan(idLengthOffset + sizeof(int), tutorialId.Length).SequenceEqual(tutorialId))
                {
                    int seedOffset = Align4(idLengthOffset + sizeof(int) + tutorialId.Length);
                    if (seedOffset + sizeof(int) <= data.Length)
                    {
                        return BitConverter.ToInt32(data, seedOffset);
                    }
                }
            }

            offset = nameOffset + 1;
        }

        throw new ApplicationException("Could not find tutorial seed in resources.assets");
    }

    private static int Align4(int value)
    {
        return (value + 3) & ~3;
    }

    private sealed class OdinReader(byte[] data, int start)
    {
        private readonly Dictionary<int, string> _types = [];
        private int _position = start;

        internal byte ReadByte()
        {
            return data[_position++];
        }

        internal void Expect(byte expected)
        {
            byte actual = ReadByte();
            if (actual != expected)
            {
                throw new ApplicationException($"Expected Odin tag {expected}, got {actual} at offset {_position - 1}");
            }
        }

        internal int ReadInt32()
        {
            int result = BitConverter.ToInt32(data, _position);
            _position += sizeof(int);
            return result;
        }

        internal long ReadInt64()
        {
            long result = BitConverter.ToInt64(data, _position);
            _position += sizeof(long);
            return result;
        }

        internal string ReadStringFast()
        {
            byte flag = ReadByte();
            int charCount = ReadInt32();
            Encoding encoding = flag == 0 ? Encoding.Latin1 : Encoding.Unicode;
            int byteCount = flag == 0 ? charCount : charCount * 2;
            string result = encoding.GetString(data, _position, byteCount);
            _position += byteCount;
            return result;
        }

        internal string? ReadType()
        {
            byte tag = ReadByte();
            if (tag is NamedNull or UnnamedNull)
            {
                return null;
            }

            if (tag == TypeId)
            {
                int id = ReadInt32();
                return _types.GetValueOrDefault(id);
            }

            if (tag == TypeName)
            {
                int id = ReadInt32();
                string name = ReadStringFast();
                _types[id] = name;
                return name;
            }

            throw new ApplicationException($"Bad Odin type tag {tag} at offset {_position - 1}");
        }

        internal int ReadDictionaryPairSeed(byte tag)
        {
            if (tag is not (NamedStartOfStructNode or UnnamedStartOfStructNode))
            {
                throw new ApplicationException($"Expected dictionary pair struct, got tag {tag} at offset {_position - 1}");
            }

            if (tag == NamedStartOfStructNode)
            {
                _ = ReadStringFast();
            }

            _ = ReadType();
            int? seed = null;
            while (true)
            {
                byte childTag = ReadByte();
                if (childTag == EndOfNode)
                {
                    break;
                }

                string? name = IsNamed(childTag) ? ReadStringFast() : null;
                if (name == "$k" && childTag == NamedInt)
                {
                    seed = ReadInt32();
                }
                else
                {
                    SkipValueBody(childTag);
                }
            }

            return seed ?? throw new ApplicationException("Dictionary pair did not contain a '$k' seed key");
        }

        internal void SkipEntry(byte tag)
        {
            if (IsNamed(tag))
            {
                _ = ReadStringFast();
            }

            SkipValueBody(tag);
        }

        private void SkipValueBody(byte tag)
        {
            switch (tag)
            {
                case NamedStartOfReferenceNode:
                case UnnamedStartOfReferenceNode:
                    _ = ReadType();
                    _position += sizeof(int);
                    SkipNodeChildren();
                    return;
                case NamedStartOfStructNode:
                case UnnamedStartOfStructNode:
                    _ = ReadType();
                    SkipNodeChildren();
                    return;
                case StartOfArray:
                    _ = ReadInt64();
                    SkipArrayItems();
                    return;
                case NamedString:
                case UnnamedString:
                    _ = ReadStringFast();
                    return;
                case NamedNull:
                case UnnamedNull:
                    return;
                case NamedInternalReference:
                case UnnamedInternalReference:
                case NamedExternalIndexReference:
                case UnnamedExternalIndexReference:
                    _position += sizeof(int);
                    return;
                case NamedExternalGuidReference:
                case UnnamedExternalGuidReference:
                    _position += 16;
                    return;
                case NamedExternalStringReference:
                case UnnamedExternalStringReference:
                    _ = ReadStringFast();
                    return;
                case PrimitiveArray:
                    int length = ReadInt32();
                    int elementSize = ReadInt32();
                    _position += length * elementSize;
                    return;
            }

            int size = FixedSize(tag);
            if (size >= 0)
            {
                _position += size;
                return;
            }

            throw new ApplicationException($"Unsupported Odin tag {tag} at offset {_position - 1}");
        }

        private void SkipNodeChildren()
        {
            while (true)
            {
                byte tag = ReadByte();
                if (tag == EndOfNode)
                {
                    return;
                }

                SkipEntry(tag);
            }
        }

        private void SkipArrayItems()
        {
            while (true)
            {
                byte tag = ReadByte();
                if (tag == EndOfArray)
                {
                    return;
                }

                SkipEntry(tag);
            }
        }

        private static int FixedSize(byte tag)
        {
            return tag switch
            {
                NamedSByte or UnnamedSByte or NamedByte or UnnamedByte or NamedBool or UnnamedBool => 1,
                NamedShort or UnnamedShort or NamedUShort or UnnamedUShort or NamedChar or UnnamedChar => 2,
                NamedInt or UnnamedInt or NamedUInt or UnnamedUInt or NamedFloat or UnnamedFloat => 4,
                NamedLong or UnnamedLong or NamedULong or UnnamedULong or NamedDouble or UnnamedDouble => 8,
                NamedDecimal or UnnamedDecimal or NamedGuid or UnnamedGuid => 16,
                _ => -1,
            };
        }
    }

    private static bool IsNamed(byte tag)
    {
        return tag is NamedStartOfReferenceNode or
            NamedStartOfStructNode or
            NamedInternalReference or
            NamedExternalIndexReference or
            NamedExternalGuidReference or
            NamedSByte or
            NamedByte or
            NamedShort or
            NamedUShort or
            NamedInt or
            NamedUInt or
            NamedLong or
            NamedULong or
            NamedFloat or
            NamedDouble or
            NamedDecimal or
            NamedChar or
            NamedString or
            NamedGuid or
            NamedBool or
            NamedNull or
            NamedExternalStringReference;
    }
}
