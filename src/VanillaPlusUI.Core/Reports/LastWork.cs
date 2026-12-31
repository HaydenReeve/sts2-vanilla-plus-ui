using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Text.Unicode;

namespace VanillaPlusUI.Core.Reports;

/// <summary>
///     Keeps the name of the mod's work in progress in a small file, for the thread that opened it.
///     The system writes the file even when the game crashes, so the next launch can tell what the mod
///     was doing.
/// </summary>
public sealed class LastWork : IDisposable
{
    /// <summary>The bytes of each text in the file.</summary>
    private const int FIELD = 64;

    private readonly byte[] bytes = new byte[FIELD];
    private readonly MemoryMappedFile file;
    private readonly MemoryMappedViewAccessor page;
    private readonly int thread = Environment.CurrentManagedThreadId;

    private int depth;

    /// <summary>
    ///     The report of the launch before, or <see langword="null"/> unless it ended during the mod's
    ///     work. It has the versions of that launch.
    /// </summary>
    public ErrorReport? Crash { get; }

    private LastWork(FileStream stream, string? modVersion, string? gameVersion)
    {
        // A file of another length would come from another version of the mod.
        stream.SetLength(3 * FIELD);
        file = MemoryMappedFile.CreateFromFile(
            stream,
            null,
            0,
            MemoryMappedFileAccess.ReadWrite,
            HandleInheritability.None,
            false
        );
        page = file.CreateViewAccessor();

        if (Read(0) is
            { } during)
        {
            Crash = new ErrorReport
            {
                Effect = ErrorEffect.EndedDuring, During = during, ModVersion = Read(1), GameVersion = Read(2),
            };
        }

        Write(0, null);
        Write(1, modVersion);
        Write(2, gameVersion);
    }

    /// <summary>Clears the name and closes the file.</summary>
    public void Dispose()
    {
        page.Write(0, (byte)0);
        page.Dispose();
        file.Dispose();
    }

    /// <summary>
    ///     Opens the file at <paramref name="path"/>, or returns <see langword="null"/> when that fails,
    ///     as it does while another copy of the game has it open.
    /// </summary>
    public static LastWork? Open(string path, string? modVersion, string? gameVersion)
    {
        try
        {
            return new LastWork(
                new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None),
                modVersion,
                gameVersion
            );
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Marks the start of work that <paramref name="entry"/> names. Work inside other work keeps the
    ///     outer name.
    /// </summary>
    public void Enter(string? entry)
    {
        if (Environment.CurrentManagedThreadId == thread && depth++ == 0)
            Write(0, entry ?? "unnamed");
    }

    /// <summary>
    ///     Marks the end of the work that the last <see cref="Enter"/> started. It does nothing for work
    ///     that began before the file was open.
    /// </summary>
    public void Exit()
    {
        if (Environment.CurrentManagedThreadId == thread && depth > 0 && --depth == 0)
            page.Write(0, (byte)0);
    }

    private string? Read(int field)
    {
        _ = page.ReadArray(field * FIELD, bytes, 0, FIELD);
        int end = Array.IndexOf(bytes, (byte)0);
        return end == 0 ? null : Encoding.UTF8.GetString(bytes, 0, end < 0 ? FIELD : end);
    }

    private void Write(int field, string? text)
    {
        Array.Clear(bytes);
        // A longer text is cut short.
        _ = Utf8.FromUtf16(text, bytes, out _, out _);
        page.WriteArray(field * FIELD, bytes, 0, FIELD);
    }
}
