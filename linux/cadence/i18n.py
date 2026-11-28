"""English / French strings. "auto" follows the session locale (LC_ALL → LC_MESSAGES → LANG)."""
from __future__ import annotations

import os

EN = {
    "app.subtitle": "Auto clicker",
    "nav.dashboard": "Dashboard", "nav.performance": "Performance", "nav.hud": "HUD", "nav.settings": "Settings",

    "state.idle": "Stopped", "state.clicking": "Clicking", "state.paused_self": "Paused — Cadence is focused",
    "state.paused_target": "Waiting for {target}",
    "ring.cps": "CPS", "ring.hint": "Press {key} or click the ring",
    "hero.profile": "Active profile", "hero.session": "Session clicks", "hero.peak": "Peak", "hero.real": "Real rate",

    "dash.profiles": "Profiles", "dash.new": "New profile", "dash.duplicate": "Duplicate", "dash.delete": "Delete",
    "dash.rate": "Click rate", "dash.interval": "{ms} ms between clicks",
    "dash.humanize": "Humanize", "dash.humanize.desc": "Random variation around the target rate, like a real hand.",
    "dash.variation": "Variation",
    "dash.input": "Input", "dash.output": "Sends", "out.left": "Left click", "out.right": "Right click",
    "out.middle": "Middle click", "out.key": "Keyboard key", "dash.key": "Key", "dash.press": "Hold each press",
    "dash.activation": "Activation", "dash.mode": "Mode", "mode.toggle": "Toggle", "mode.hold": "Hold to click",
    "dash.hotkey": "Shortcut",
    "dash.target": "Targeting", "dash.target.only": "Only click inside the game",
    "dash.target.process": "Game window", "dash.target.desc": "Process or window class. Roblox on Linux runs in Sober: \"sober\".",
    "dash.safe": "Anti-crash limit", "dash.safe.desc": "Roblox reads at most one click per frame; flooding it can crash the client.",
    "dash.safe.capped": "Capped at {cps} CPS by the anti-crash limit",
    "dash.identity": "Profile", "dash.name": "Name", "dash.color": "Colour",

    "perf.live": "Live CPS", "perf.interval": "Average interval", "perf.jitter": "Jitter", "perf.session": "Session clicks",
    "perf.peak": "Peak CPS", "perf.uptime": "Active time", "perf.cpu": "CPU (Cadence)", "perf.ram": "Memory",
    "perf.threads": "Threads", "perf.history": "Click rate · last 60 s", "perf.reset": "Reset statistics",
    "perf.fps": "Game FPS", "perf.fps.desc": "Linux does not let one app read another app's frame rate. For an FPS counter in Sober, use MangoHud: flatpak override --user --env=MANGOHUD=1 org.vinegarhq.Sober",

    "hud.preview": "Preview", "hud.enabled": "Show the HUD", "hud.appearance": "Appearance", "hud.theme": "Theme",
    "theme.glass": "Glass", "theme.solid": "Solid", "theme.minimal": "Minimal", "theme.neon": "Neon",
    "hud.accent": "Accent", "hud.opacity": "Opacity", "hud.scale": "Size", "hud.radius": "Corner radius",
    "hud.border": "Border", "border.none": "None", "border.subtle": "Subtle", "border.accent": "Accent",
    "border.glow": "Glow", "border.animated": "Animated", "hud.font": "Font",
    "hud.rows": "Content", "hud.row.state": "State", "hud.row.cps": "Clicks per second", "hud.row.profile": "Profile",
    "hud.row.clicks": "Session clicks", "hud.row.cpu": "CPU usage",
    "hud.image": "Image", "hud.image.choose": "Choose…", "hud.image.clear": "Remove", "hud.image.none": "No image",
    "hud.image.filter": "Images",
    "hud.position": "Position", "hud.edit": "Move / resize in game", "hud.edit.done": "Done",
    "hud.edit.desc": "Drag the HUD anywhere, scroll over it to resize. Shortcut: {key}",
    "hud.reset_pos": "Reset position",
    "hudrow.cps": "CPS", "hudrow.clicks": "Clicks", "hudrow.cpu": "CPU",
    "hud.on": "ON", "hud.off": "OFF", "hud.paused": "PAUSED",

    "set.general": "General", "set.language": "Language", "lang.auto": "Automatic", "lang.en": "English", "lang.fr": "Français",
    "set.autostart": "Start with the session", "set.start_tray": "Start minimised to the tray",
    "set.close_tray": "Closing the window keeps Cadence in the tray", "set.tray": "Tray icon",
    "set.animations": "Animations",
    "set.shortcuts": "Global shortcuts", "set.emergency": "Emergency stop", "set.hud_toggle": "Show / hide HUD",
    "set.hud_edit": "Edit HUD in game", "set.shortcuts.desc": "Shortcuts are observed, never blocked: the key still reaches the game.",
    "set.data": "Data", "set.reset": "Reset all settings", "set.reset.confirm": "Reset every setting and profile?",
    "set.open_folder": "Open config folder",
    "set.about": "About", "about.version": "Version", "about.session": "Display server",
    "about.shortcuts": "Global shortcuts", "about.ok": "Working", "about.unavailable": "Unavailable",
    "about.fair": "Cadence only emits standard X11 input, exactly like a physical mouse or keyboard. It never reads or modifies game memory, injects code, or touches anti-cheat. Follow the rules of the games you play.",

    "hotkey.none": "None", "hotkey.press": "Press a key…", "key.middle": "Middle click",
    "tray.show": "Open Cadence", "tray.start": "Start", "tray.stop": "Stop", "tray.hud": "HUD", "tray.quit": "Quit",
    "toast.profile": "Profile: {name}", "toast.hud.on": "HUD shown", "toast.hud.off": "HUD hidden",
    "toast.emergency": "Emergency stop", "toast.edit": "HUD edit mode — drag it, scroll to resize",
    "toast.reset": "Settings reset",
    "common.cancel": "Cancel", "common.reset": "Reset",
    "err.title": "Cadence needs an X11 session",
    "err.body": "No X11 display could be opened. On Linux Mint, choose the \"Cinnamon\" session (X11) on the login screen — Wayland sessions do not allow global clicks.",
    "warn.wayland": "Wayland session: clicks and shortcuts only work with X11 apps. Use the Cinnamon (X11) session for best results.",
    "warn.record": "Global shortcuts are unavailable on this X server (XInput 2.1 missing). Use the start button or the tray.",
}

FR = {
    "app.subtitle": "Auto clicker",
    "nav.dashboard": "Tableau de bord", "nav.performance": "Performances", "nav.hud": "HUD", "nav.settings": "Réglages",

    "state.idle": "Arrêté", "state.clicking": "Clic en cours", "state.paused_self": "En pause — Cadence est au premier plan",
    "state.paused_target": "En attente de {target}",
    "ring.cps": "CPS", "ring.hint": "Appuie sur {key} ou clique l'anneau",
    "hero.profile": "Profil actif", "hero.session": "Clics (session)", "hero.peak": "Pic", "hero.real": "Cadence réelle",

    "dash.profiles": "Profils", "dash.new": "Nouveau profil", "dash.duplicate": "Dupliquer", "dash.delete": "Supprimer",
    "dash.rate": "Cadence de clic", "dash.interval": "{ms} ms entre deux clics",
    "dash.humanize": "Humaniser", "dash.humanize.desc": "Variation aléatoire autour de la cadence, comme une vraie main.",
    "dash.variation": "Variation",
    "dash.input": "Entrée", "dash.output": "Envoie", "out.left": "Clic gauche", "out.right": "Clic droit",
    "out.middle": "Clic molette", "out.key": "Touche clavier", "dash.key": "Touche", "dash.press": "Durée d'appui",
    "dash.activation": "Activation", "dash.mode": "Mode", "mode.toggle": "Bascule", "mode.hold": "Maintenir pour cliquer",
    "dash.hotkey": "Raccourci",
    "dash.target": "Ciblage", "dash.target.only": "Cliquer uniquement dans le jeu",
    "dash.target.process": "Fenêtre du jeu", "dash.target.desc": "Processus ou classe de fenêtre. Roblox sur Linux tourne dans Sober : « sober ».",
    "dash.safe": "Limite anti-crash", "dash.safe.desc": "Roblox lit au plus un clic par image ; le saturer peut faire crasher le client.",
    "dash.safe.capped": "Limité à {cps} CPS par la limite anti-crash",
    "dash.identity": "Profil", "dash.name": "Nom", "dash.color": "Couleur",

    "perf.live": "CPS en direct", "perf.interval": "Intervalle moyen", "perf.jitter": "Gigue", "perf.session": "Clics (session)",
    "perf.peak": "CPS max", "perf.uptime": "Temps actif", "perf.cpu": "CPU (Cadence)", "perf.ram": "Mémoire",
    "perf.threads": "Threads", "perf.history": "Cadence · 60 dernières secondes", "perf.reset": "Réinitialiser les stats",
    "perf.fps": "FPS du jeu", "perf.fps.desc": "Linux ne permet pas à une appli de lire les FPS d'une autre. Pour un compteur dans Sober, utilise MangoHud : flatpak override --user --env=MANGOHUD=1 org.vinegarhq.Sober",

    "hud.preview": "Aperçu", "hud.enabled": "Afficher le HUD", "hud.appearance": "Apparence", "hud.theme": "Thème",
    "theme.glass": "Verre", "theme.solid": "Plein", "theme.minimal": "Minimal", "theme.neon": "Néon",
    "hud.accent": "Accent", "hud.opacity": "Opacité", "hud.scale": "Taille", "hud.radius": "Arrondi",
    "hud.border": "Bordure", "border.none": "Aucune", "border.subtle": "Discrète", "border.accent": "Accent",
    "border.glow": "Halo", "border.animated": "Animée", "hud.font": "Police",
    "hud.rows": "Contenu", "hud.row.state": "État", "hud.row.cps": "Clics par seconde", "hud.row.profile": "Profil",
    "hud.row.clicks": "Clics (session)", "hud.row.cpu": "Utilisation CPU",
    "hud.image": "Image", "hud.image.choose": "Choisir…", "hud.image.clear": "Retirer", "hud.image.none": "Aucune image",
    "hud.image.filter": "Images",
    "hud.position": "Position", "hud.edit": "Déplacer / redimensionner en jeu", "hud.edit.done": "Terminé",
    "hud.edit.desc": "Fais glisser le HUD, molette dessus pour la taille. Raccourci : {key}",
    "hud.reset_pos": "Position par défaut",
    "hudrow.cps": "CPS", "hudrow.clicks": "Clics", "hudrow.cpu": "CPU",
    "hud.on": "ON", "hud.off": "OFF", "hud.paused": "PAUSE",

    "set.general": "Général", "set.language": "Langue", "lang.auto": "Automatique", "lang.en": "English", "lang.fr": "Français",
    "set.autostart": "Lancer avec la session", "set.start_tray": "Démarrer réduit dans la zone de notification",
    "set.close_tray": "Fermer la fenêtre garde Cadence dans la zone de notification", "set.tray": "Icône de notification",
    "set.animations": "Animations",
    "set.shortcuts": "Raccourcis globaux", "set.emergency": "Arrêt d'urgence", "set.hud_toggle": "Afficher / masquer le HUD",
    "set.hud_edit": "Modifier le HUD en jeu", "set.shortcuts.desc": "Les raccourcis sont observés, jamais bloqués : la touche arrive quand même au jeu.",
    "set.data": "Données", "set.reset": "Tout réinitialiser", "set.reset.confirm": "Réinitialiser tous les réglages et profils ?",
    "set.open_folder": "Ouvrir le dossier de config",
    "set.about": "À propos", "about.version": "Version", "about.session": "Serveur d'affichage",
    "about.shortcuts": "Raccourcis globaux", "about.ok": "Fonctionnels", "about.unavailable": "Indisponibles",
    "about.fair": "Cadence n'envoie que des entrées X11 standard, exactement comme une vraie souris ou un vrai clavier. Il ne lit ni ne modifie jamais la mémoire du jeu, n'injecte aucun code et ne touche pas à l'anti-cheat. Respecte les règles des jeux auxquels tu joues.",

    "hotkey.none": "Aucun", "hotkey.press": "Appuie sur une touche…", "key.middle": "Clic molette",
    "tray.show": "Ouvrir Cadence", "tray.start": "Démarrer", "tray.stop": "Arrêter", "tray.hud": "HUD", "tray.quit": "Quitter",
    "toast.profile": "Profil : {name}", "toast.hud.on": "HUD affiché", "toast.hud.off": "HUD masqué",
    "toast.emergency": "Arrêt d'urgence", "toast.edit": "Mode édition du HUD — glisse-le, molette pour la taille",
    "toast.reset": "Réglages réinitialisés",
    "common.cancel": "Annuler", "common.reset": "Réinitialiser",
    "err.title": "Cadence a besoin d'une session X11",
    "err.body": "Impossible d'ouvrir un affichage X11. Sur Linux Mint, choisis la session « Cinnamon » (X11) sur l'écran de connexion — les sessions Wayland n'autorisent pas les clics globaux.",
    "warn.wayland": "Session Wayland : les clics et raccourcis ne marchent qu'avec les applis X11. Utilise la session Cinnamon (X11) pour un résultat optimal.",
    "warn.record": "Raccourcis globaux indisponibles sur ce serveur X (XInput 2.1 absent). Utilise le bouton ou l'icône de notification.",
}

LANGUAGES = {"en": EN, "fr": FR}
_current = EN
listeners: list = []


def detect() -> str:
    for var in ("LC_ALL", "LC_MESSAGES", "LANG", "LANGUAGE"):
        value = os.environ.get(var, "")
        if value and value not in ("C", "POSIX"):
            return "fr" if value.lower().startswith("fr") else "en"
    return "en"


def resolve(setting: str) -> str:
    return setting if setting in LANGUAGES else detect()


def apply(setting: str) -> str:
    global _current
    code = resolve(setting)
    changed = LANGUAGES[code] is not _current
    _current = LANGUAGES[code]
    if changed:
        for fn in list(listeners):
            fn()
    return code


def T(key: str, /, **kw) -> str:
    text = _current.get(key) or EN.get(key) or key
    return text.format(**kw) if kw else text
