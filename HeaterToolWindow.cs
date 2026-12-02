using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using System;
using System.Runtime.InteropServices;

namespace GPU_Heater_VS
{
    [Guid("c8d4a6e2-1b3f-4e5a-9a8c-7f2e1d0b3a4c")]
    public class HeaterToolWindow : ToolWindowPane
    {
        public HeaterToolWindow() : base(null)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (HeaterPackage.Instance == null)
            {
                var shell = ServiceProvider.GlobalProvider.GetService(typeof(SVsShell)) as IVsShell;
                Guid packageGuid = new Guid(HeaterPackage.PackageGuidString);
                shell?.LoadPackage(ref packageGuid, out _);
            }

            this.Caption = "GPU-Heater Coder";
            this.Content = new HeaterToolWindowControl();
        }
    }
}