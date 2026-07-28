document.addEventListener("click", (event) => {
    const button = event.target.closest("[data-password-toggle]");
    if (!button) {
        return;
    }

    const fieldId = button.getAttribute("data-password-toggle");
    const field = fieldId ? document.getElementById(fieldId) : null;
    if (!field) {
        return;
    }

    const showPassword = field.type === "password";
    field.type = showPassword ? "text" : "password";

    const icon = button.querySelector("i");
    if (icon) {
        icon.classList.toggle("bi-eye", !showPassword);
        icon.classList.toggle("bi-eye-slash", showPassword);
    }

    button.setAttribute(
        "aria-label",
        showPassword ? "Hide password" : "Show password");
});

window.workSyncReports = {
    copyText: async (text) => {
        await navigator.clipboard.writeText(text);
    },
    downloadTextFile: (fileName, text) => {
        const blob = new Blob([text], { type: "text/plain;charset=utf-8" });
        const url = URL.createObjectURL(blob);
        const link = document.createElement("a");
        link.href = url;
        link.download = fileName;
        link.click();
        URL.revokeObjectURL(url);
    }
};
