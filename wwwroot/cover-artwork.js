// Capture resource errors because they do not bubble. The fallback itself is never retried.
document.addEventListener("error", (event) => {
    const image = event.target;
    if (!(image instanceof HTMLImageElement) || !image.hasAttribute("data-cover-artwork")) return;
    if (image.getAttribute("src") === "/images/station.png") return;
    image.src = "/images/station.png";
}, true);
