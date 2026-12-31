# Shows the WhoAteMyRAM icon in the top bar of Ubuntu, and its notifications. Started by tray.js: reads JSON lines, writes the clicks.
import json
import os
import sys

import gi

gi.require_version("Gtk", "3.0")
gi.require_version("AyatanaAppIndicator3", "0.1")
from gi.repository import AyatanaAppIndicator3 as Indicator  # noqa: E402
from gi.repository import Gio, GLib, Gtk  # noqa: E402


def say(word):
    print(word, flush=True)


icon = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "web", "icon.png")
tray = Indicator.Indicator.new("whoatemyram", os.path.realpath(icon), Indicator.IndicatorCategory.SYSTEM_SERVICES)
tray.set_title("WhoAteMyRAM")
menu = Gtk.Menu()
info = [Gtk.MenuItem(label="") for _ in range(3)]
for item in info:
    item.connect("activate", lambda _: say("open"))
    menu.append(item)
menu.append(Gtk.SeparatorMenuItem())
opener, optimize, leave = (Gtk.MenuItem(label=t) for t in ("Open WhoAteMyRAM", "Optimize…", "Quit"))
for item, word in ((opener, "open"), (optimize, "optimize"), (leave, "quit")):
    item.connect("activate", lambda _, w=word: say(w))
    menu.append(item)
menu.show_all()
tray.set_menu(menu)
tray.set_status(Indicator.IndicatorStatus.ACTIVE)


def shown(*_):  # false on desktops without a place for such icons
    say("ready" if tray.get_property("connected") else "hidden")


NOTES, NOTES_PATH = "org.freedesktop.Notifications", "/org/freedesktop/Notifications"
pages = {}  # number of a notification -> the page its button opens
bus, markup = None, True
try:
    bus = Gio.bus_get_sync(Gio.BusType.SESSION, None)
    markup = "body-markup" in bus.call_sync(NOTES, NOTES_PATH, NOTES, "GetCapabilities", None, GLib.VariantType("(as)"), Gio.DBusCallFlags.NONE, 2000, None).unpack()[0]
except GLib.Error:  # no session bus, or its notifications are not ready yet
    pass


def heard(_bus, _sender, _path, _interface, signal, args):
    number, *rest = args.unpack()
    if signal == "ActionInvoked" and number in pages:
        say("go " + pages.pop(number))
    elif signal == "NotificationClosed":
        pages.pop(number, None)


def notify(n):
    if not bus:
        return
    body = GLib.markup_escape_text(n["body"], -1) if markup else n["body"]  # names of programs are not markup
    hints = {"desktop-entry": GLib.Variant("s", "whoatemyram"), "urgency": GLib.Variant("y", 1)}
    if n["image"]:
        hints["image-path"] = GLib.Variant("s", "file://" + GLib.uri_escape_string(n["image"], "/", False))
    args = GLib.Variant("(susssasa{sv}i)", ("WhoAteMyRAM", 0, os.path.realpath(icon), n["title"], body, ["default", n["button"], "go", n["button"]], hints, -1))

    def sent(source, result):
        try:
            pages[source.call_finish(result).unpack()[0]] = n["page"]
        except GLib.Error:
            pass

    bus.call(NOTES, NOTES_PATH, NOTES, "Notify", args, GLib.VariantType("(u)"), Gio.DBusCallFlags.NONE, -1, None, sent)


rest = b""


def receive(source, condition):
    global rest
    data = os.read(0, 65536)  # not readline: it would keep a second line to itself until more arrives
    if not data:  # the engine has ended
        Gtk.main_quit()
        return False
    *lines, rest = (rest + data).split(b"\n")
    for line in lines:
        data = json.loads(line)
        if "notice" in data:
            notify(data["notice"])
        else:
            show(data)
    return True


def show(data):
    for i, item in enumerate(info):
        text = data["lines"][i] if i < len(data["lines"]) else ""
        item.set_label(text)
        item.set_visible(bool(text))
    optimize.set_label(data["optimize"])


tray.connect("notify::connected", shown)
if bus:
    bus.signal_subscribe(NOTES, NOTES, None, NOTES_PATH, None, Gio.DBusSignalFlags.NONE, heard)
GLib.io_add_watch(sys.stdin, GLib.IO_IN | GLib.IO_HUP, receive)
Gtk.main()
