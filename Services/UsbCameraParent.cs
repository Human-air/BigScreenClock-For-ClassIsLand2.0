using System.Runtime.InteropServices;

namespace EveningSelfStudyClock.Services;

/// <summary>查找 USB 复合摄像头接口所属的物理设备实例。</summary>
internal static class UsbCameraParent
{
    private const int MaxDeviceIdLength = 200; // MAX_DEVICE_ID_LEN，含末尾的 NUL。
    private const uint StringProperty = 0x12; // DEVPROP_TYPE_STRING
    private static readonly DevicePropertyKey InstanceIdKey = new(
        new Guid("78C34FC8-104A-4ACA-9EA4-524D52996E57"), 256);

    internal static unsafe string? Find(string interfacePath)
    {
        if (!OperatingSystem.IsWindows() ||
            !interfacePath.StartsWith(@"\\?\USB#VID_", StringComparison.OrdinalIgnoreCase))
            return null;

        char* idBuffer = stackalloc char[MaxDeviceIdLength];
        uint bufferSize = MaxDeviceIdLength * sizeof(char);
        if (CM_Get_Device_Interface_PropertyW(interfacePath, in InstanceIdKey, out uint propertyType,
                idBuffer, ref bufferSize, 0) != 0 || propertyType != StringProperty)
            return null;

        var interfaceId = new string(idBuffer);
        var function = interfaceId.IndexOf("&MI_", StringComparison.OrdinalIgnoreCase);
        if (function < 0 ||
            CM_Locate_DevNodeW(out uint device, interfaceId, 0) != 0 ||
            CM_Get_Parent(out uint parent, device, 0) != 0 ||
            CM_Get_Device_IDW(parent, idBuffer, MaxDeviceIdLength, 0) != 0)
            return null;

        // 只接受同型号的 USB 复合父设备，避免把共用集线器的摄像头合在一起。
        var parentId = new string(idBuffer);
        return parentId.StartsWith(interfaceId[..function] + @"\", StringComparison.OrdinalIgnoreCase)
            ? parentId
            : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct DevicePropertyKey(Guid formatId, uint propertyId)
    {
        private readonly Guid _formatId = formatId;
        private readonly uint _propertyId = propertyId;
    }

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern unsafe uint CM_Get_Device_Interface_PropertyW(string deviceInterface,
        in DevicePropertyKey propertyKey, out uint propertyType, char* propertyBuffer,
        ref uint propertyBufferSize, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint device, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_Parent(out uint parent, uint device, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern unsafe uint CM_Get_Device_IDW(uint device, char* buffer, uint bufferLength, uint flags);
}
