"""Entry point: python3 -m cadence [--tray]"""
from __future__ import annotations

import sys


def main(argv: list[str] | None = None) -> int:
    argv = list(sys.argv[1:] if argv is None else argv)
    if "--version" in argv:
        from . import __version__
        print(f"Cadence {__version__}")
        return 0
    try:
        import gi
        gi.require_version("Gtk", "3.0")
        from gi.repository import GLib, Gtk
    except (ImportError, ValueError):
        print("Cadence needs GTK 3 for Python: sudo apt install python3-gi python3-gi-cairo gir1.2-gtk-3.0",
              file=sys.stderr)
        return 1
    try:
        from . import x11
    except OSError:
        print("Cadence needs libX11 and libXtst: sudo apt install libx11-6 libxtst6", file=sys.stderr)
        return 1

    from . import APP_ID, i18n
    from .settings import SettingsStore

    if not x11.available():
        i18n.apply(SettingsStore().load().general.language)
        if Gtk.init_check(None)[0]:
            dlg = Gtk.MessageDialog(message_type=Gtk.MessageType.ERROR, buttons=Gtk.ButtonsType.CLOSE,
                                    text=i18n.T("err.title"))
            dlg.format_secondary_text(i18n.T("err.body"))
            dlg.run()
        print(i18n.T("err.body"), file=sys.stderr)
        return 1

    GLib.set_prgname("cadence")
    GLib.set_application_name("Cadence")
    start_hidden = "--tray" in argv

    class CadenceApp(Gtk.Application):
        def __init__(self) -> None:
            super().__init__(application_id=APP_ID)
            self.controller = None
            self._first = True

        def do_startup(self) -> None:
            Gtk.Application.do_startup(self)
            from .app import Controller
            self.controller = Controller(self)
            self.hold()  # keep running in the tray when the window is hidden

        def do_activate(self) -> None:
            c = self.controller
            hide = self._first and (start_hidden or c.settings.general.start_in_tray) and c.tray_available()
            self._first = False
            if not hide:
                c.show_window()

    app = CadenceApp()
    return app.run([sys.argv[0]])


if __name__ == "__main__":
    sys.exit(main())
