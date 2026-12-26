[🇬🇧 Read in English](SECURITY.md)

# Política de Seguridad — FoxuMarsDisplay

## Versiones soportadas

| Versión | Soporte |
| --- | --- |
| Última versión (`main`) | Sí |
| Versiones anteriores | No (actualiza a la última versión) |

## Cómo reportar una vulnerabilidad

**No reportes vulnerabilidades de seguridad mediante issues públicos en GitHub.**

Envía un aviso privado a través de GitHub Security Advisories:

- **GitHub Security Advisories:** <https://github.com/oscarlosu-lab/FoxuMarsDisplay/security/advisories/new>
- **Novedades y avisos oficiales:** <https://t.me/oscarlosu_lab>

Incluye en tu reporte:
1. Una descripción clara de la vulnerabilidad y su impacto potencial.
2. Pasos reproducibles o una prueba de concepto mínima.
3. Versión afectada y detalles del sistema operativo.

Nuestro objetivo es acusar recibo en un plazo máximo de **72 horas** y coordinar contigo la corrección y divulgación responsable.

## Verificación de lanzamientos

- Descarga instaladores y binarios oficiales **únicamente** desde <https://github.com/oscarlosu-lab/FoxuMarsDisplay/releases>.
- Verifica siempre la integridad de los archivos con `SHA256SUMS.txt` cuando esté disponible.
- FoxuMarsDisplay se comunica localmente con las pantallas USB y nunca recopila telemetría ni transmite credenciales.
- Todas las funciones de red de `v2.2.0` están **desactivadas por defecto** y son opcionales:
  - **Control remoto Web/REST local:** solo loopback (`127.0.0.1`) con token Bearer/query opcional.
  - **Panel inalámbrico QR:** visor de navegador en LAN protegido por token criptográfico de emparejamiento.
  - **Exportación Home Assistant MQTT:** se conecta únicamente a tu propio broker (TLS opcional) y publica solo métricas numéricas de hardware — nunca títulos de ventanas, nombres de juegos, canciones ni direcciones IP.
  - **Diagnóstico USB 1-clic (`--diagnose`):** lectura PnP/registro que enmascara los números de serie y omite rutas locales.
