"""Ver-Traza.py · Tarea 3 · muestra en la consola la traza de una notificación, como la cascada de Jaeger.

Uso:  python Ver-Traza.py                  → la última traza de «POST api/v1/notificaciones»
      python Ver-Traza.py <traceId>        → esa traza

Lee la API v3 de Jaeger (http://localhost:16686/api/v3). Sirve para comprobar sin abrir el navegador que una
notificación es UNA sola traza que pasa por gateway → usuarios → plantillas → cola → envios → auditoria.
"""
import datetime as dt
import json
import sys
import urllib.parse
import urllib.request

JAEGER = "http://localhost:16686/api/v3"


def get(url):
    with urllib.request.urlopen(url, timeout=10) as r:
        return json.load(r)


def spans_de(respuesta):
    """Aplana la respuesta OTLP de Jaeger: una lista de (servicio, span)."""
    salida = []
    for rs in respuesta.get("result", {}).get("resourceSpans", []):
        servicio = next((a["value"]["stringValue"] for a in rs["resource"]["attributes"] if a["key"] == "service.name"), "?")
        for ss in rs.get("scopeSpans", []):
            salida += [(servicio, sp) for sp in ss.get("spans", [])]
    return salida


def ultima_traza():
    ahora = dt.datetime.now(dt.UTC)
    q = {
        "query.service_name": "gateway", "query.operation_name": "POST api/v1/notificaciones",
        "query.start_time_min": (ahora - dt.timedelta(minutes=15)).isoformat().replace("+00:00", "Z"),
        "query.start_time_max": (ahora + dt.timedelta(seconds=5)).isoformat().replace("+00:00", "Z"),
        "query.search_depth": "20",
    }
    spans = spans_de(get(f"{JAEGER}/traces?{urllib.parse.urlencode(q)}"))
    if not spans:
        sys.exit("No hay trazas de POST api/v1/notificaciones en los últimos 15 minutos.")
    # traceId de la traza más reciente
    return max(spans, key=lambda s: int(s[1]["startTimeUnixNano"]))[1]["traceId"]


def main():
    sys.stdout.reconfigure(encoding="utf-8")   # la consola de Windows no imprime «→» sin esto
    trace_id = sys.argv[1] if len(sys.argv) > 1 else ultima_traza()
    spans = spans_de(get(f"{JAEGER}/traces/{trace_id}"))
    por_id = {sp["spanId"]: (svc, sp) for svc, sp in spans}
    hijos = {}
    for svc, sp in spans:
        hijos.setdefault(sp.get("parentSpanId", ""), []).append(sp["spanId"])
    inicio = min(int(sp["startTimeUnixNano"]) for _, sp in spans)

    print(f"traceId {trace_id} · {len(spans)} spans · servicios: {', '.join(sorted({s for s, _ in spans}))}")

    def pintar(span_id, nivel):
        svc, sp = por_id[span_id]
        ini = (int(sp["startTimeUnixNano"]) - inicio) / 1e6
        dur = (int(sp["endTimeUnixNano"]) - int(sp["startTimeUnixNano"])) / 1e6
        print(f"{ini:8.1f} ms  {dur:8.1f} ms  {'  ' * nivel}[{svc}] {sp['name']}")
        for h in sorted(hijos.get(span_id, []), key=lambda i: int(por_id[i][1]["startTimeUnixNano"])):
            pintar(h, nivel + 1)

    raices = [i for i, (_, sp) in por_id.items() if sp.get("parentSpanId", "") not in por_id]
    for r in sorted(raices, key=lambda i: int(por_id[i][1]["startTimeUnixNano"])):
        pintar(r, 0)
    if len(raices) > 1:
        print(f"\nAVISO: {len(raices)} raíces: la traza está partida.")


if __name__ == "__main__":
    main()
