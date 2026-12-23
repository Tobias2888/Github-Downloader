using System.Runtime.InteropServices;

namespace GithubDownloader.Daemon.Services;

/// <summary>Checks a Linux account's password through PAM.</summary>
public interface IPasswordAuthenticator
{
    /// <summary>Returns true when PAM accepts the password and the account is usable.</summary>
    bool Authenticate(string userName, string password);
}

public sealed class PamAuthenticator : IPasswordAuthenticator
{
    private const string PamLibrary = "libpam.so.0";
    private const int PamSuccess = 0;
    private const int PamBufErr = 5;
    private const int PamConvErr = 19;
    private const int PamSilent = 0x8000;
    private const int PamDisallowNullAuthtok = 0x0001;
    private const int PamPromptEchoOff = 1;
    private const int PamPromptEchoOn = 2;

    private readonly string _serviceName;

    public PamAuthenticator(string serviceName)
    {
        _serviceName = serviceName;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ConversationCallback(int messageCount, IntPtr messages, IntPtr responses, IntPtr appData);

    [StructLayout(LayoutKind.Sequential)]
    private struct PamConversation
    {
        public IntPtr Callback;
        public IntPtr AppData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PamResponse
    {
        public IntPtr Text;
        public int ReturnCode;
    }

    [DllImport(PamLibrary, EntryPoint = "pam_start")]
    private static extern int PamStart([MarshalAs(UnmanagedType.LPUTF8Str)] string serviceName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string user, IntPtr conversation, out IntPtr handle);

    [DllImport(PamLibrary, EntryPoint = "pam_authenticate")]
    private static extern int PamAuthenticate(IntPtr handle, int flags);

    [DllImport(PamLibrary, EntryPoint = "pam_acct_mgmt")]
    private static extern int PamAccountManagement(IntPtr handle, int flags);

    [DllImport(PamLibrary, EntryPoint = "pam_end")]
    private static extern int PamEnd(IntPtr handle, int status);

    public bool Authenticate(string userName, string password)
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        ConversationCallback callback = Converse;
        GCHandle passwordHandle = GCHandle.Alloc(password);
        IntPtr conversation = Marshal.AllocHGlobal(Marshal.SizeOf<PamConversation>());
        try
        {
            Marshal.StructureToPtr(new PamConversation
            {
                Callback = Marshal.GetFunctionPointerForDelegate(callback),
                AppData = GCHandle.ToIntPtr(passwordHandle)
            }, conversation, false);

            int status = PamStart(_serviceName, userName, conversation, out IntPtr handle);
            if (status != PamSuccess)
            {
                if (handle != IntPtr.Zero)
                {
                    PamEnd(handle, status);
                }
                return false;
            }

            status = PamAuthenticate(handle, PamSilent | PamDisallowNullAuthtok);
            if (status == PamSuccess)
            {
                // Rejects expired or locked accounts.
                status = PamAccountManagement(handle, PamSilent | PamDisallowNullAuthtok);
            }
            PamEnd(handle, status);
            return status == PamSuccess;
        }
        finally
        {
            Marshal.FreeHGlobal(conversation);
            passwordHandle.Free();
            GC.KeepAlive(callback);
        }
    }

    // PAM frees the responses with free(); Marshal.AllocHGlobal and StringToCoTaskMemUTF8 use malloc on Linux.
    private static int Converse(int messageCount, IntPtr messages, IntPtr responses, IntPtr appData)
    {
        if (messageCount <= 0 || messageCount > 32)
        {
            return PamConvErr;
        }

        int responseSize = Marshal.SizeOf<PamResponse>();
        IntPtr responseArray = Marshal.AllocHGlobal(responseSize * messageCount);
        if (responseArray == IntPtr.Zero)
        {
            return PamBufErr;
        }
        for (int offset = 0; offset < responseSize * messageCount; offset++)
        {
            Marshal.WriteByte(responseArray, offset, 0);
        }

        string password = (string)GCHandle.FromIntPtr(appData).Target!;
        for (int index = 0; index < messageCount; index++)
        {
            IntPtr message = Marshal.ReadIntPtr(messages, index * IntPtr.Size);
            int style = Marshal.ReadInt32(message);
            if (style == PamPromptEchoOff)
            {
                Marshal.WriteIntPtr(responseArray, index * responseSize, Marshal.StringToCoTaskMemUTF8(password));
            }
            else if (style == PamPromptEchoOn)
            {
                // Only the password is known here; any other question (such as a one-time code) cannot be answered.
                FreeResponses(responseArray, index, responseSize);
                return PamConvErr;
            }
        }

        Marshal.WriteIntPtr(responses, responseArray);
        return PamSuccess;
    }

    private static void FreeResponses(IntPtr responseArray, int count, int responseSize)
    {
        for (int index = 0; index < count; index++)
        {
            IntPtr text = Marshal.ReadIntPtr(responseArray, index * responseSize);
            if (text != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(text);
            }
        }
        Marshal.FreeHGlobal(responseArray);
    }
}
