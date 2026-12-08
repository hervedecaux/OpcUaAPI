// Flux SSE ouvert directement par le navigateur (EventSource), comme le ferait une page web cliente.
// EventSource ne sait pas envoyer d'en-tête : la clé passe en ?apiKey= et l'origine de cette application
// doit figurer dans Cors:AllowedOrigins de l'API.
const sources = new Map();
let nextId = 1;

export function start(dotnet, url) {
    const id = nextId++;
    const es = new EventSource(url);
    es.onopen = () => dotnet.invokeMethodAsync("OnBrowserState", "ouvert");
    es.addEventListener("datachange", e => dotnet.invokeMethodAsync("OnBrowserData", e.data));
    es.onerror = () => dotnet.invokeMethodAsync("OnBrowserState",
        es.readyState === EventSource.CLOSED
            ? "fermé (erreur : 401, CORS refusé ou API injoignable ; voir la console du navigateur)"
            : "erreur, reconnexion automatique du navigateur");
    sources.set(id, es);
    return id;
}

export function stop(id) {
    const es = sources.get(id);
    if (es) {
        es.close();
        sources.delete(id);
    }
}
