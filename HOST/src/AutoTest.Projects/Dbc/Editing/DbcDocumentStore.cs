using System.Security.Cryptography;
using System.Text;
using AutoTest.Projects.Project;

namespace AutoTest.Projects.Dbc.Editing;

public sealed record DbcFileReceipt(string Path, string Sha256, int Revision);
public static class DbcDocumentStore
{
    public static async Task<(DbcWorkbenchDocument Document, DbcFileReceipt Receipt)> OpenAsync(
        string file, CancellationToken ct = default)
    {
        var path = Path.GetFullPath(file);
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new ProjectDataException("DBC_FILE", "DBC 文件不存在。");
        byte[] data;
        try
        {
            data = await BoundedProjectFileReader.ReadAsync(path, 4 * 1024 * 1024, ct);
        }
        catch (InvalidDataException error)
        {
            throw new ProjectDataException("DBC_FILE", "DBC 文件为空或超过 4 MB：" + error.Message);
        }
        var source = DbcSource.Load(data); // fail closed for non-UTF8 sources
        var document = DbcWorkbenchDocument.Import(Path.GetFileNameWithoutExtension(path), source.Text);
        return (document, new DbcFileReceipt(path, source.Sha256, document.Model.Revision));
    }
    public static async Task<DbcFileReceipt> SaveAsync(DbcWorkbenchDocument document, string file,
        string? expectedFileHash, CancellationToken ct = default)
    {
        var path = Path.GetFullPath(file);
        var parent = Path.GetDirectoryName(path)
            ?? throw new ProjectDataException("DBC_FILE", "DBC 文件路径无效。");
        Directory.CreateDirectory(parent);
        var hadExisting = File.Exists(path);

        async Task VerifyPreviousAsync(CancellationToken token)
        {
            if (!File.Exists(path) || string.IsNullOrWhiteSpace(expectedFileHash))
                throw new ProjectDataException("DBC_FILE_CONFLICT",
                    "DBC 文件已被其他操作创建、删除或修改，请重新打开。");
            await using var existing = new FileStream(path, FileMode.Open,
                FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
            var currentSha = Convert.ToHexString(
                await SHA256.HashDataAsync(existing, token));
            if (!string.Equals(currentSha, expectedFileHash,
                    StringComparison.OrdinalIgnoreCase))
                throw new ProjectDataException("DBC_FILE_CONFLICT",
                    "DBC 在编辑期间已被外部修改，请重新打开，不能覆盖。");
        }

        if (hadExisting)
            await VerifyPreviousAsync(ct);
        else if (!string.IsNullOrEmpty(expectedFileHash))
            throw new ProjectDataException("DBC_FILE_CONFLICT",
                "原有 DBC 已消失，禁止将旧编辑结果当成新文件写入。");

        var bytes = new UTF8Encoding(false).GetBytes(document.ExportText());
        if (bytes.Length is < 1 or > 4 * 1024 * 1024)
            throw new ProjectDataException("DBC_FILE",
                "DBC 编辑结果为空或超过 4 MB，无法安全保存。");
        var nextSha = Hash(bytes);

        // An unchanged save is not a new revision or a reason to leave a
        // backup. The source bytes have already been checked against the
        // editor's observed fingerprint.
        if (hadExisting &&
            string.Equals(nextSha, expectedFileHash, StringComparison.OrdinalIgnoreCase))
            return new DbcFileReceipt(path, nextSha, document.Model.Revision);

        var temporary = Path.Combine(parent, "." + Path.GetFileName(path) +
            "." + Guid.NewGuid().ToString("N") + ".tmp");
        var backup = path + "." + Guid.NewGuid().ToString("N") + ".bak";
        var replaced = false;
        var created = false;
        var committed = false;
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 65536,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await output.WriteAsync(bytes, ct);
                await output.FlushAsync(ct);
                output.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            if (hadExisting)
            {
                // Recheck immediately before atomic replace. A user may edit
                // the standalone file while AutoTest exports the DBC text.
                await VerifyPreviousAsync(ct);
                File.Replace(temporary, path, backup);
                replaced = true;
            }
            else
            {
                if (File.Exists(path))
                    throw new ProjectDataException("DBC_FILE_CONFLICT",
                        "另一个编辑器已创建目标 DBC，禁止覆盖。");
                File.Move(temporary, path);
                created = true;
            }

            // The editor must reopen exactly the bytes it claims to have
            // saved, not accept a successful File.Replace as proof of DBC.
            var verified = await OpenAsync(path, CancellationToken.None);
            if (!string.Equals(verified.Receipt.Sha256, nextSha,
                    StringComparison.OrdinalIgnoreCase))
                throw new IOException("DBC 写入后的回读指纹不一致，保存未完成。");
            committed = true;
            return new DbcFileReceipt(path, nextSha, verified.Receipt.Revision);
        }
        catch
        {
            // Restore only our own replacement, never an external edit.
            // If another writer now owns the path, preserve the backup for
            // explicit recovery rather than silently overwriting their work.
            try
            {
                if ((replaced || created) && File.Exists(path))
                {
                    await using var check = new FileStream(path, FileMode.Open,
                        FileAccess.Read, FileShare.Read, 65536,
                        FileOptions.Asynchronous);
                    var actual = Convert.ToHexString(
                        await SHA256.HashDataAsync(check, CancellationToken.None));
                    await check.DisposeAsync();
                    if (string.Equals(actual, nextSha,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        if (replaced && File.Exists(backup))
                            File.Replace(backup, path, null);
                        else if (created)
                            File.Delete(path);
                    }
                }
            }
            catch (Exception recoveryError) when (
                recoveryError is IOException or UnauthorizedAccessException or
                ProjectDataException)
            {
                // Original failed save remains the error; leave the recovery
                // backup if the current owner cannot be proven.
            }
            throw;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            if (committed && File.Exists(backup))
            {
                try { File.Delete(backup); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
}
