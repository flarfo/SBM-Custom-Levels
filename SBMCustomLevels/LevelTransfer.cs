using System;
using System.IO;
using System.IO.Compression;
using Catobyte.Networking;

namespace SBM_CustomLevels
{
    // A level as the host sends it. Guests play it straight from this, so they don't need a copy of their own, and
    // nothing depends on what the files are called on either computer.
    public sealed class LevelPackage
    {
        // compressed size limit: a whole level has to fit in Steam's 512 KB send buffer, which drops what doesn't
        private const int MaxPackedBytes = 400 * 1024;
        private const int MaxTextBytes = 64 * 1024 * 1024;

        // the host's name for the world and position in it, only used for display
        public string worldName;
        public int levelNumber;
        public LevelManager.LevelType levelType;
        // contents of the level file
        public string text;

        // returns null if the level is too big to send
        public byte[] Pack()
        {
            using (var buffer = new MemoryStream())
            {
                using (var zip = new GZipStream(buffer, CompressionMode.Compress, true))
                using (var writer = new BinaryWriter(zip))
                {
                    byte[] textBytes = System.Text.Encoding.UTF8.GetBytes(text);

                    if (textBytes.Length > MaxTextBytes)
                    {
                        return null;
                    }

                    writer.Write(worldName ?? "");
                    writer.Write(levelNumber);
                    writer.Write((byte)levelType);
                    writer.Write(textBytes.Length);
                    writer.Write(textBytes);
                }

                return buffer.Length <= MaxPackedBytes ? buffer.ToArray() : null;
            }
        }

        // throws if the data isn't a complete level
        public static LevelPackage Unpack(byte[] data)
        {
            using (var zip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress))
            using (var reader = new BinaryReader(zip))
            {
                var package = new LevelPackage
                {
                    worldName = reader.ReadString(),
                    levelNumber = reader.ReadInt32(),
                    levelType = (LevelManager.LevelType)reader.ReadByte()
                };

                int length = reader.ReadInt32();

                if (length <= 0 || length > MaxTextBytes)
                {
                    throw new InvalidDataException("Invalid level size: " + length);
                }

                byte[] textBytes = reader.ReadBytes(length);

                if (textBytes.Length != length)
                {
                    throw new InvalidDataException("Incomplete level.");
                }

                package.text = System.Text.Encoding.UTF8.GetString(textBytes);

                return package;
            }
        }
    }

    // puts the parts of a level back together; the channel is reliable, so they arrive in order
    public sealed class LevelAssembler
    {
        private MemoryStream buffer;
        private int nextPart;
        private int partCount;

        // returns the whole level's data once the last part is in, and null until then
        public byte[] Add(ModMessage message)
        {
            if (message.part == 0)
            {
                buffer = new MemoryStream();
                nextPart = 0;
                partCount = message.partCount;
            }

            if (buffer == null || message.part != nextPart || message.partCount != partCount)
            {
                buffer = null;
                return null;
            }

            buffer.Write(message.bytes, 0, message.length);
            nextPart++;

            if (nextPart < partCount)
            {
                return null;
            }

            byte[] data = buffer.ToArray();
            buffer = null;

            return data;
        }
    }

    public sealed class ModMessage : NetworkData
    {
        public enum Kind : byte
        {
            Invalid = 0,
            // a guest announcing that it has the mod
            Hello = 1,
            // part of a level the host is starting
            Level = 2,
            // the host has left the level
            ReturnToMenu = 3
        }

        // change whenever the messages do: only guests with the same number count as having the mod
        public const byte ProtocolVersion = 1;

        // the game can't send more than 64 KB at once
        public const int MaxPartBytes = 32 * 1024;

        public Kind kind;
        public byte version;
        public ushort part;
        public ushort partCount;
        public ushort length;
        public byte[] bytes;

        public override void Serialize(ISerializer ser)
        {
            ser.Write((byte)kind);
            ser.Write(version);

            if (kind != Kind.Level)
            {
                return;
            }

            ser.Write(part);
            ser.Write(partCount);
            ser.Write(length);

            for (int i = 0; i < length; i++)
            {
                ser.Write(bytes[i]);
            }
        }

        public override void Deserialize(IDeserializer deser)
        {
            kind = (Kind)deser.Read<byte>();
            version = deser.Read<byte>();

            if (kind != Kind.Level)
            {
                return;
            }

            part = deser.Read<ushort>();
            partCount = deser.Read<ushort>();
            length = deser.Read<ushort>();

            if (length > MaxPartBytes)
            {
                kind = Kind.Invalid;
                return;
            }

            bytes = new byte[length];

            for (int i = 0; i < length; i++)
            {
                bytes[i] = deser.Read<byte>();
            }
        }
    }
}
