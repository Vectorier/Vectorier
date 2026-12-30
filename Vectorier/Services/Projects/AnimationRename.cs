using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using Vectorier.Services.IO;

namespace Vectorier.Services.Projects;

internal static class AnimationRename
{
    public static async Task RenameAsync(IFileSystem fs, string folder, string movesPath, string oldName, string newName)
    {
        string from = VPath.Combine(folder, oldName);
        string to = VPath.Combine(folder, newName);
        byte[]? original = await fs.FileExistsAsync(movesPath) ? await fs.ReadAllBytesAsync(movesPath) : null;
        byte[]? updated = original == null ? null : UpdateMoves(original, oldName, newName);

        await MoveAsync(fs, from, to);
        if (updated == null) return;
        try
        {
            await fs.WriteAllBytesAsync(movesPath, updated);
        }
        catch
        {
            await MoveAsync(fs, to, from);
            // Browser storage can truncate the file before a write fails.
            if (!fs.SupportsNativePaths)
                await fs.WriteAllBytesAsync(movesPath, original!);
            throw;
        }
    }

    private static async Task MoveAsync(IFileSystem fs, string from, string to)
    {
        if (!from.Equals(to, StringComparison.OrdinalIgnoreCase))
        {
            await fs.MoveFileAsync(from, to);
            return;
        }

        // A case-only rename can point to the same file on disk.
        string temp = VPath.Combine(VPath.GetDirectory(from), Guid.NewGuid().ToString("N") + ".tmp");
        await fs.MoveFileAsync(from, temp);
        try { await fs.MoveFileAsync(temp, to); }
        catch
        {
            await fs.MoveFileAsync(temp, from);
            throw;
        }
    }

    private static byte[]? UpdateMoves(byte[] data, string oldName, string newName)
    {
        Encoding encoding = new UTF8Encoding(false, true);
        string text;
        try { text = encoding.GetString(data); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            encoding = Encoding.GetEncoding(1251, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            text = encoding.GetString(data);
        }

        // Patch just the attribute values. Saving the whole tree would reformat every move.
        string xml = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        var document = XDocument.Parse(xml, LoadOptions.SetLineInfo);
        var matches = document.Descendants("Moves").Elements().Attributes()
            .Where(a => a.Name.LocalName.Equals("FileName", StringComparison.OrdinalIgnoreCase)
                && a.Value.Equals(oldName, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0) return null;

        int offset = text.Length - xml.Length;
        var lines = Regex.Matches(xml, @"\r\n?|\n").Select(m => offset + m.Index + m.Length).Prepend(offset).ToArray();
        var result = new StringBuilder(text);
        string escaped = SecurityElement.Escape(newName);
        foreach (IXmlLineInfo attribute in matches.AsEnumerable().Reverse())
        {
            int position = lines[attribute.LineNumber - 1] + attribute.LinePosition - 1;
            int quote = text.IndexOfAny(['"', '\''], position);
            int end = text.IndexOf(text[quote], quote + 1);
            result.Remove(quote + 1, end - quote - 1).Insert(quote + 1, escaped);
        }
        return encoding.GetBytes(result.ToString());
    }
}
