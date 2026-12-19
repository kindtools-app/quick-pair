using System.Runtime.InteropServices;

namespace DeviceTray.Platform.Bluetooth;

/// <summary>A device node's Device Manager problem code (cfgmgr32; WinRT device properties do not expose it).</summary>
internal static partial class DevNodeStatus
{
    private const uint CrSuccess = 0;
    private const uint DnHasProblem = 0x00000400;

    /// <summary>The problem code, 0 when the device works, null when the node is not found.</summary>
    public static uint? GetProblemCode(string instanceId)
    {
        if (CM_Locate_DevNodeW(out uint node, instanceId, 0) != CrSuccess)
        {
            return null;
        }

        if (CM_Get_DevNode_Status(out uint status, out uint problem, node, 0) != CrSuccess)
        {
            return null;
        }

        return (status & DnHasProblem) != 0 ? problem : 0;
    }

    [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [LibraryImport("cfgmgr32.dll")]
    private static partial uint CM_Get_DevNode_Status(out uint status, out uint problemNumber, uint devInst, uint flags);
}
