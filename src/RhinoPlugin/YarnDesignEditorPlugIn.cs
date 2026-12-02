using System.Drawing;
using System.Runtime.InteropServices;
using Rhino.PlugIns;
using Rhino.UI;

// Rhino identifies the plugin by this assembly GUID.
[assembly: Guid("3734f578-7b02-4229-bc30-07030807f1dc")]

namespace YarnDesignEditor
{
    public class YarnDesignEditorPlugIn : PlugIn
    {
        public YarnDesignEditorPlugIn()
        {
            Instance = this;
        }

        public static YarnDesignEditorPlugIn Instance { get; private set; } = null!;

        // Created in OnLoad, before the Yarn Editor panel can be shown.
        public YarnPreviewConduit Preview { get; private set; } = null!;

        protected override LoadReturnCode OnLoad(ref string errorMessage)
        {
            Panels.RegisterPanel(this, typeof(YarnEditorPanel), "Yarn Editor", SystemIcons.Application);
            Preview = new YarnPreviewConduit { Enabled = true };
            return LoadReturnCode.Success;
        }
    }
}
