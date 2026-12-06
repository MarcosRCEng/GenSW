using System.Runtime.InteropServices;

namespace GenSW.OptimizationWorker;

internal static class LinuxWorkerSandbox
{
    private const int SetNoNewPrivileges = 38;
    private const int SeccompSyscall = 317;
    private const uint SetModeFilter = 1;
    private const uint SynchronizeThreads = 1;
    private const ushort LoadWord = 0x20;
    private const ushort JumpEqual = 0x15;
    private const ushort JumpSet = 0x45;
    private const ushort Return = 0x06;
    private const uint Allow = 0x7fff0000;
    private const uint Deny = 0x00050001; // EPERM
    private const uint NotImplemented = 0x00050026; // ENOSYS
    private const uint X64AuditArch = 0xc000003e;
    private const uint CompatSyscall = 0x40000000;

    internal static bool Install()
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            Prctl(SetNoNewPrivileges, 1, 0, 0, 0) != 0)
            return false;

        // Runs before consuming the request or loading HiGHS. Bubblewrap has
        // already created the namespaces and dropped its setup capabilities.
        Filter[] filter =
        [
            new(LoadWord, 0, 0, 4), // seccomp_data.arch
            new(JumpEqual, 1, 0, X64AuditArch),
            new(Return, 0, 0, Deny),
            new(LoadWord, 0, 0, 0), // seccomp_data.nr
            new(JumpSet, 0, 1, CompatSyscall),
            new(Return, 0, 0, NotImplemented),
            new(JumpEqual, 0, 1, 435), // clone3: let libc fall back to clone
            new(Return, 0, 0, NotImplemented),
            new(JumpEqual, 9, 0, 272), // unshare
            new(JumpEqual, 8, 0, 308), // setns
            new(JumpEqual, 7, 0, 155), // pivot_root
            new(JumpEqual, 6, 0, 165), // mount
            new(JumpEqual, 5, 0, 166), // umount2
            new(JumpEqual, 1, 0, 56), // clone
            new(Return, 0, 0, Allow),
            new(LoadWord, 0, 0, 16), // seccomp_data.args[0], low word
            new(JumpSet, 1, 0, 0x7e020080), // CLONE_NEW* flags
            new(Return, 0, 0, Allow),
            new(Return, 0, 0, Deny),
        ];

        var pinned = GCHandle.Alloc(filter, GCHandleType.Pinned);
        try
        {
            var program = new Program((ushort)filter.Length, pinned.AddrOfPinnedObject());
            // The CLR can create threads before managed entry. Cover them too.
            return Syscall(SeccompSyscall, SetModeFilter, SynchronizeThreads, ref program) == 0;
        }
        finally
        {
            pinned.Free();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Filter(ushort Code, byte JumpTrue, byte JumpFalse, uint Operand);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Program(ushort Length, nint Filter);

    [DllImport("libc", EntryPoint = "prctl")]
    private static extern int Prctl(int option, nuint second, nuint third, nuint fourth, nuint fifth);

    [DllImport("libc", EntryPoint = "syscall")]
    private static extern nint Syscall(nint number, uint operation, uint flags, ref Program program);
}
