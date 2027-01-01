using System.Text;

namespace VisorTray.Core.Scratchpad;

public readonly record struct ScratchpadStats(
    int CharacterCount,
    int LineCount,
    int WordCount,
    bool IsEmpty);

/// <summary>
/// Pure-C# local plain-text scratchpad store persisting atomically to
/// %LOCALAPPDATA%\VisorTray\scratchpad.txt with zero network calls.
/// </summary>
public sealed class LocalScratchpadStore
{
    public string FilePath { get; }

    public LocalScratchpadStore(string? filePath = null)
    {
        FilePath = string.IsNullOrWhiteSpace(filePath)
            ? GetDefaultScratchpadPath()
            : filePath;
    }

    public static string GetDefaultScratchpadPath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".local",
                "share");
        }

        return Path.Combine(localAppData, "VisorTray", "scratchpad.txt");
    }

    public string Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return string.Empty;
            }

            return File.ReadAllText(FilePath, Encoding.UTF8);
        }
        catch
        {
            return string.Empty;
        }
    }

    public ScratchpadStats Save(string? content)
    {
        string text = content ?? string.Empty;
        WriteAtomic(text);
        return ComputeStats(text);
    }

    public string AppendLine(string? line, string? currentContent = null)
    {
        string trimmed = (line ?? string.Empty).Trim();
        string existing = currentContent ?? Load();

        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return existing;
        }

        string updated;
        if (string.IsNullOrWhiteSpace(existing))
        {
            updated = trimmed;
        }
        else if (existing.EndsWith('\n'))
        {
            updated = existing + trimmed;
        }
        else
        {
            updated = existing + Environment.NewLine + trimmed;
        }

        WriteAtomic(updated);
        return updated;
    }

    public ScratchpadStats Clear()
    {
        WriteAtomic(string.Empty);
        return ComputeStats(string.Empty);
    }

    public static ScratchpadStats ComputeStats(string? content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return new ScratchpadStats(0, 0, 0, IsEmpty: true);
        }

        string normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
        int charCount = normalized.Length;
        int lineCount = 1;
        for (int i = 0; i < normalized.Length; i++)
        {
            if (normalized[i] == '\n')
            {
                lineCount++;
            }
        }

        int wordCount = 0;
        bool inWord = false;
        for (int i = 0; i < normalized.Length; i++)
        {
            if (char.IsWhiteSpace(normalized[i]))
            {
                inWord = false;
            }
            else if (!inWord)
            {
                inWord = true;
                wordCount++;
            }
        }

        return new ScratchpadStats(
            CharacterCount: charCount,
            LineCount: lineCount,
            WordCount: wordCount,
            IsEmpty: string.IsNullOrWhiteSpace(normalized));
    }

    private void WriteAtomic(string text)
    {
        string? directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best-effort cleanup */ }
            }
        }
    }
}
