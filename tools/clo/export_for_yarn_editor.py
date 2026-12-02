# Exports the open CLO garment for the Yarn Design Editor (DESIGN.md, simpler CLO import): the OBJ with the draped
# garment and the avatar, and the pattern JSON with the outlines and seams, as OBJ.obj and pattern.json in one folder.
#
# Two ways to use it:
# - From the editor (Junke, 2026-10-15). Register this file once in CLO: Plugin tab > Plug-in Manager > + ADD, named
#   "Export to Yarn Editor". In Rhino, "Get from CLO..." in the Yarn Editor panel asks for a folder and writes a
#   request. Then click "Export to Yarn Editor" in CLO's Plugin tab. The script exports into that folder and answers,
#   and the editor imports the garment or adds the pose.
# - Alone: click "Export to Yarn Editor" without a request from the editor, or run this file with Edit > Python Script,
#   or drag it into the CLO window. It asks for the folder, and exports nothing if the user cancels. The garment is then
#   imported in Rhino with "Import CLO garment...".
#
# The editor and this script talk through two files in Documents/YarnEditor: request.json, written by the editor with an
# id and the folder, and result.json, written here with the same id, whether the export worked, and a message.
#
# The CLO documentation lists the fields of ImportExportOption but not what they mean or their defaults. The values set
# below were chosen for what the editor needs (DESIGN.md Section 9) and checked on 2026-10-15 in CLO 2026.1 on the
# T-shirt of sample/clo: the export has the same 2D meshes as the manual export there, five panels, and 15 seams. The
# script prints every option, so a later CLO version can be compared.
#
# API used, from developer.clo3d.com: export_api.ExportOBJ(path, ImportExportOption) exports with the given options
# and does not open the export dialog; pattern_api.ExportPatternJSON(path); pattern_api.GetPatternCount();
# utility_api.GetProjectName(); ApiTypes.ImportExportOption(). The folder dialog is not from the CLO API: it is the one
# of Windows, called through ctypes, which comes with CLO's Python 3.11.8 (checked by Junke, 2026-10-15). CLO's Python
# has no Qt binding, and its tkinter cannot open windows (see pick_folder).

import json
import os

import ApiTypes
import export_api
import pattern_api
import utility_api

EXCHANGE = os.path.expanduser("~").replace("\\", "/") + "/Documents/YarnEditor"
REQUEST = EXCHANGE + "/request.json"
RESULT = EXCHANGE + "/result.json"

# A request from the editor is used once.
request = None
if os.path.isfile(REQUEST):
    with open(REQUEST, encoding="utf-8") as f:
        request = json.load(f)
    os.remove(REQUEST)


def answer(ok, message):
    print(message)
    if request is None:
        return
    # Written to another name first, so the editor never reads half a file.
    with open(RESULT + ".tmp", "w", encoding="utf-8") as f:
        json.dump({"id": request["id"], "ok": ok, "message": message}, f)
    os.replace(RESULT + ".tmp", RESULT)


# The folder the user picks, or "" if the user cancels. The dialog is the folder dialog of Windows (IFileOpenDialog with
# FOS_PICKFOLDERS), opened in Documents/YarnEditor and owned by the CLO window, so it stays in front of it. It is called
# through ctypes. tkinter was tried first: CLO's Python has the tkinter module and the Tcl and Tk DLLs, but not the Tcl
# library folder (init.tcl), so no Tk window can open (2026-10-15).
def pick_folder():
    import ctypes

    ole32 = ctypes.oledll.ole32  # an OleDLL function raises OSError when it returns a failed HRESULT
    shell32 = ctypes.oledll.shell32
    user32 = ctypes.windll.user32
    user32.GetForegroundWindow.restype = ctypes.c_void_p

    class GUID(ctypes.Structure):
        _fields_ = [("a", ctypes.c_uint32), ("b", ctypes.c_uint16), ("c", ctypes.c_uint16), ("d", ctypes.c_ubyte * 8)]

    def guid(text):
        g = GUID()
        ole32.CLSIDFromString(ctypes.c_wchar_p(text), ctypes.byref(g))
        return g

    # Method `index` of the COM object `obj`, counted in its table of methods. IUnknown has 0 to 2 (2 is Release),
    # IModalWindow adds 3 (Show), IFileDialog adds 4 to 26, among them 9 SetOptions, 12 SetFolder, 17 SetTitle, and
    # 20 GetResult. IShellItem adds 3 to 7, among them 5 GetDisplayName.
    def method(obj, index, *argtypes):
        table = ctypes.cast(obj, ctypes.POINTER(ctypes.POINTER(ctypes.c_void_p)))[0]
        return ctypes.WINFUNCTYPE(ctypes.c_long, ctypes.c_void_p, *argtypes)(table[index])

    def check(hr):
        if hr < 0:
            raise ctypes.WinError(hr)

    if not os.path.isdir(EXCHANGE):
        os.makedirs(EXCHANGE)
    owner = user32.GetForegroundWindow()  # the CLO window, where the user just started this script
    # CLO's main thread has usually set up COM already; then this returns S_FALSE and must still be balanced.
    initialized = ctypes.windll.ole32.CoInitializeEx(None, 2) >= 0  # COINIT_APARTMENTTHREADED
    dialog = ctypes.c_void_p()
    try:
        ole32.CoCreateInstance(ctypes.byref(guid("{DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7}")), None, 1,  # FileOpenDialog
                               ctypes.byref(guid("{D57C7288-D4AD-4768-BE02-9D969532D960}")), ctypes.byref(dialog))  # IFileOpenDialog
        check(method(dialog, 9, ctypes.c_uint)(dialog, 0x20 | 0x40))  # SetOptions: FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM
        check(method(dialog, 17, ctypes.c_wchar_p)(dialog, "Folder for the Yarn Editor export of " + (utility_api.GetProjectName() or "this project")))
        start = ctypes.c_void_p()
        shell32.SHCreateItemFromParsingName(ctypes.c_wchar_p(EXCHANGE.replace("/", "\\")), None,
                                            ctypes.byref(guid("{43826D1E-E718-42EE-BC55-A1E261C37BFE}")), ctypes.byref(start))  # IShellItem
        try:
            check(method(dialog, 12, ctypes.c_void_p)(dialog, start))  # SetFolder
        finally:
            method(start, 2)(start)
        hr = method(dialog, 3, ctypes.c_void_p)(dialog, owner)  # Show
        if hr == 0x800704C7 - 2 ** 32:  # HRESULT_FROM_WIN32(ERROR_CANCELLED): the user cancelled
            return ""
        check(hr)
        item = ctypes.c_void_p()
        check(method(dialog, 20, ctypes.POINTER(ctypes.c_void_p))(dialog, ctypes.byref(item)))  # GetResult
        try:
            name = ctypes.c_void_p()
            check(method(item, 5, ctypes.c_uint, ctypes.POINTER(ctypes.c_void_p))(item, 0x80058000, ctypes.byref(name)))  # GetDisplayName(SIGDN_FILESYSPATH)
            folder = ctypes.wstring_at(name.value)
            ctypes.windll.ole32.CoTaskMemFree(name)
        finally:
            method(item, 2)(item)
        return folder.replace("\\", "/")
    finally:
        if dialog.value:
            method(dialog, 2)(dialog)
        if initialized:
            ctypes.windll.ole32.CoUninitialize()


try:
    # The first run (2026-10-15) wrote an empty OBJ and pattern JSON: the project open in CLO had no pattern pieces.
    count = pattern_api.GetPatternCount()
    if count == 0:
        raise Exception("The open CLO project has no pattern pieces. Open the garment in CLO, then export again.")
    folder = request["folder"].replace("\\", "/") if request is not None else pick_folder()
    if folder:
        if not os.path.isdir(folder):
            os.makedirs(folder)

        options = ApiTypes.ImportExportOption()
        options.bExportGarment = True  # the garment, one group per pattern piece
        options.bExportAvatar = True  # the avatar, shown in the 3D preview
        options.bSingleObject = False  # keeps one group per pattern piece
        options.bThin = True  # one layer of fabric, not a thick shell
        options.bUnifiedUVCoordinates = False  # UVs stay the 2D pattern at real size, not packed into one square
        options.scale = 1.0  # millimetres, as the pattern JSON
        options.bSaveInZip = False  # plain files, not a zip
        for field in sorted(f for f in dir(options) if not f.startswith("_")):
            print("option", field, "=", getattr(options, field))

        obj_path = folder + "/OBJ.obj"
        json_path = folder + "/pattern.json"
        print("ExportOBJ wrote:", export_api.ExportOBJ(obj_path, options))
        if not os.path.isfile(obj_path):
            raise Exception("ExportOBJ did not write " + obj_path)
        if not pattern_api.ExportPatternJSON(json_path):
            raise Exception("ExportPatternJSON failed for " + json_path)
except Exception as e:
    answer(False, str(e))
    raise

if folder:
    answer(True, "Exported " + str(count) + " pattern pieces to " + folder)
else:
    print("No folder was picked. Nothing was exported.")
