(() => {
    const menu = document.getElementById("nav");
    const button = document.querySelector('[aria-controls="nav"]');
    if (!menu || !button || !window.bootstrap) return;
    const navbar = button.closest("nav");
    const isOpen = () => menu.classList.contains("show") && button.getClientRects().length;
    const close = () => bootstrap.Collapse.getOrCreateInstance(menu, { toggle: false }).hide();
    navbar.addEventListener("keydown", event => {
        if (event.key !== "Escape" || !isOpen()) return;
        event.preventDefault();
        close();
        button.focus();
    });
    document.addEventListener("click", event => {
        if (isOpen() && !navbar.contains(event.target)) close();
    });
})();
