using System.Runtime.InteropServices;
using Rhino;
using Rhino.Commands;
using Rhino.UI;

namespace YarnDesignEditor
{
    [Guid("d189cdad-51b1-4b7f-a520-16902f3dab45")]
    public class YarnEditorCommand : Command
    {
        public override string EnglishName => "YarnEditor";

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            Panels.OpenPanel(typeof(YarnEditorPanel));
            return Result.Success;
        }
    }
}
