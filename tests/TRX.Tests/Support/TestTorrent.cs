using System.Security.Cryptography;
using TRX.Core.Bencode;
using TRX.Core.Torrents;

namespace TRX.Tests.Support;

/// <summary>Monta torrents de teste com conteúdo aleatório e hashes de verdade.</summary>
public sealed class TestTorrent
{
    private TestTorrent(byte[] bytes, TorrentMetainfo metainfo, byte[] content, IReadOnlyList<(string Path, byte[] Data)> files)
    {
        Bytes = bytes;
        Metainfo = metainfo;
        Content = content;
        Files = files;
    }

    public TorrentMetainfo Metainfo { get; }

    /// <summary>O arquivo .torrent em bencode.</summary>
    public byte[] Bytes { get; }

    public string SaveTo(string directory)
    {
        var path = System.IO.Path.Combine(directory, Metainfo.Name + ".torrent");
        File.WriteAllBytes(path, Bytes);
        return path;
    }

    /// <summary>Todos os arquivos juntos, na ordem do torrent.</summary>
    public byte[] Content { get; }

    public IReadOnlyList<(string Path, byte[] Data)> Files { get; }

    public byte[] Piece(int index)
    {
        var start = (int)(index * Metainfo.PieceLength);
        return Content[start..(start + (int)Metainfo.GetPieceSize(index))];
    }

    public static TestTorrent Create(int pieceLength, params (string Path, int Length)[] files)
        => CreateWithSeed(1234, pieceLength, files);

    public static TestTorrent CreateWithSeed(int seed, int pieceLength, params (string Path, int Length)[] files)
        => Build(seed, pieceLength, "http://127.0.0.1:1/announce", files);

    /// <summary>Torrent que anuncia em <paramref name="announce"/> (por exemplo um tracker UDP de teste).</summary>
    public static TestTorrent CreateWithTracker(string announce, int pieceLength, params (string Path, int Length)[] files)
        => Build(1234, pieceLength, announce, files);

    private static TestTorrent Build(int seed, int pieceLength, string announce, (string Path, int Length)[] files)
    {
        var random = new Random(seed);
        var data = files.Select(f =>
        {
            var bytes = new byte[f.Length];
            random.NextBytes(bytes);
            return (f.Path, bytes);
        }).ToList();
        var content = data.SelectMany(f => f.bytes).ToArray();

        var pieceCount = (content.Length + pieceLength - 1) / pieceLength;
        var pieces = new byte[pieceCount * 20];
        for (var i = 0; i < pieceCount; i++)
        {
            var piece = content.AsSpan(i * pieceLength, Math.Min(pieceLength, content.Length - i * pieceLength));
            SHA1.HashData(piece, pieces.AsSpan(i * 20));
        }

        var info = new BDictionary
        {
            ["piece length"] = new BInteger(pieceLength),
            ["pieces"] = new BString(pieces),
        };
        if (files.Length == 1 && !files[0].Path.Contains('/'))
        {
            info["name"] = new BString(files[0].Path);
            info["length"] = new BInteger(files[0].Length);
        }
        else
        {
            info["name"] = new BString("teste");
            info["files"] = new BList(files.Select(f => (BValue)new BDictionary
            {
                ["length"] = new BInteger(f.Length),
                ["path"] = new BList(f.Path.Split('/').Select(s => (BValue)new BString(s))),
            }));
        }

        var bytes = BencodeEncoder.Encode(new BDictionary
        {
            ["announce"] = new BString(announce),
            ["info"] = info,
        });
        return new TestTorrent(bytes, TorrentMetainfo.Parse(bytes), content, data);
    }
}

/// <summary>Pasta temporária apagada no fim do teste.</summary>
public sealed class TempDirectory : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("trx-teste-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
