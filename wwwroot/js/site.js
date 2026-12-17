(() => {
    const toggle = document.getElementById("themeToggle");
    const icons = Array.from(toggle.querySelectorAll("[data-key]"));
    const storageKey = "riverRoom.theme";
    let index = 0;

    function applyTheme() {
        const current = icons[index];
        const next = icons[(index + 1) % icons.length];
        document.documentElement.dataset.theme = current.dataset.key;
        for (const icon of icons) {
            icon.toggleAttribute("hidden", icon !== current);
        }
        toggle.title = "Switch theme to " + next.dataset.name + " (current " + current.dataset.name + ")";
        toggle.setAttribute("aria-label", toggle.title);
    }

    try {
        const saved = localStorage.getItem(storageKey);
        index = Math.max(0, icons.findIndex(icon => icon.dataset.key === saved));
    } catch {
        // Storage may be unavailable in private browsing.
    }
    applyTheme();

    toggle.addEventListener("click", () => {
        index = (index + 1) % icons.length;
        applyTheme();
        try {
            localStorage.setItem(storageKey, icons[index].dataset.key);
        } catch {
            // Keep the current selection for this page.
        }
    });
})();
