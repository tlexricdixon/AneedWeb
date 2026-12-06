(function () {
    var _paq = window._paq = window._paq || [];
    _paq.push(['trackPageView']);
    _paq.push(['enableLinkTracking']);

    var base = "//analytics.aneedstatic.live/matomo/";
    _paq.push(['setTrackerUrl', base + 'matomo.php']);
    _paq.push(['setSiteId', '1']);

    var d = document;
    var g = d.createElement('script');
    var s = d.getElementsByTagName('script')[0];
    g.async = true;
    g.src = base + 'matomo.js';
    s.parentNode.insertBefore(g, s);
})();
