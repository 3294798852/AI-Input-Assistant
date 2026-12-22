using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using InputAssistant.Core;

namespace InputAssistant.Adapters.Storage;

public sealed class WindowsCredentials : ICredentials
{
    private static string Name(Guid id) => "InputAssistant/" + id.ToString("N");
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Entry
    {
        public uint Flags, Type;
        public string? Target, Comment;
        public long Written;
        public uint Size;
        public nint Blob;
        public uint Persistence, AttributeCount;
        public nint Attributes, Alias, Username;
    }
    public string Get(Guid id)
    {
        if (!CredReadW(Name(id), 1, 0, out var data))
            throw new AssistantException("没有找到此连接的凭据，请重新填写。");
        try
        {
            var entry = Marshal.PtrToStructure<Entry>(data);
            return Marshal.PtrToStringUni(entry.Blob, checked((int)entry.Size / 2))!;
        }
        finally { CredFree(data); }
    }
    public unsafe void Put(Guid id, string secret)
    {
        if (string.IsNullOrWhiteSpace(secret) || secret.Any(char.IsControl))
            throw new AssistantException("凭据为空或含换行。");
        byte[] bytes = Encoding.Unicode.GetBytes(secret);
        try
        {
            fixed (byte* ptr = bytes)
            {
                var entry = new Entry { Type = 1, Target = Name(id), Persistence = 2,
                    Size = (uint)bytes.Length, Blob = (nint)ptr };
                if (!CredWriteW(ref entry, 0)) throw new AssistantException("未能保存到 Windows 凭据管理器。");
            }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    public void Delete(Guid id)
    {
        if (!CredDeleteW(Name(id), 1, 0) && Marshal.GetLastWin32Error() != 1168)
            throw new AssistantException("无法移除旧凭据。请检查 Windows 凭据管理器中的 " + Name(id));
    }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CredReadW(string target, uint kind, int flags, out nint data);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CredWriteW(ref Entry entry, int flags);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CredDeleteW(string name, uint type, int flags);
    [DllImport("advapi32.dll")] private static extern void CredFree(nint buffer);
}
