<div align="center">

<br>

🌐 &nbsp;**Español**&nbsp; · &nbsp;[**English**](README.en.md)

<br>

<img src="Jellyfin.Plugin.JellyTuner/Resources/logo.png" alt="JellyTuner" width="640">

**Plugin para Jellyfin** que convierte tus canales IPTV en un **proveedor nativo de Live TV**,
con renovación automática de tokens, fuentes de respaldo y guía EPG automática,
**sin tuner externo y sin transcodificar**.

<br>

[![Last Commit](https://img.shields.io/github/last-commit/BORNIOS/JellyTuner?style=flat-square&color=00A4DC&label=último%20commit)](https://github.com/BORNIOS/JellyTuner/commits/main)
[![CI Build](https://img.shields.io/github/actions/workflow/status/BORNIOS/JellyTuner/build.yaml?style=flat-square&color=00A4DC&label=CI)](https://github.com/BORNIOS/JellyTuner/actions/workflows/build.yaml)
[![Jellyfin](https://img.shields.io/badge/Jellyfin-12.1%2B-00A4DC?style=flat-square&logo=jellyfin&logoColor=white)](https://jellyfin.org)
[![Downloads](https://img.shields.io/github/downloads/BORNIOS/JellyTuner/total?style=flat-square&color=00A4DC&label=descargas)](https://github.com/BORNIOS/JellyTuner/releases)
[![License](https://img.shields.io/github/license/BORNIOS/JellyTuner?style=flat-square&color=555)](LICENSE)

</div>

---

## 🧭 ¿Qué es JellyTuner?

En IPTV cada canal es una dirección web, y esas direcciones suelen dar problemas: algunas cambian cada pocos minutos, otras esconden el video detrás de una página y otras llevan un token que caduca. **JellyTuner hace de intermediario**: Jellyfin le pide el canal, el plugin lo resuelve, lo mantiene vivo y se lo entrega. Los canales aparecen en **Live TV** de Jellyfin como cualquier canal de televisión, en todos tus clientes.

---

## 🆕 Novedades en 2.0

> **¿Vienes de JellyTV?** El plugin cambió de nombre a **JellyTuner** y Jellyfin lo trata como un plugin nuevo. Instala JellyTuner, abre **Panel → Plugins → JellyTuner → Resumen** y pulsa **Importar desde JellyTV**: trae canales, respaldos, proxies, fuentes EPG, cuentas y ajustes en un paso. Después desinstala JellyTV.

- 🔐 **Cuentas Xtream Codes** con importación por categoría. Un canal ocupa **una sola conexión** de la cuenta aunque lo vean varios clientes, y la verificación de salud nunca gasta la última conexión libre.
- 📟 **Portales STBEmu (MAC)** como un proveedor más del Catálogo.
- 📺 **Nuevos proveedores gratuitos:** Canela TV y The Roku Channel (solo los canales sin DRM).
- 🏷️ **Tipos de canal propios:** Directo, FAST, Extraído (antes «Tokenizado»), Xtream Codes y STBEmu.
- 📶 **Calidad adaptativa sin transcodificar** en canales FAST: el canal abre rápido en una calidad ligera y sube solo a 720p o 1080p (nunca 4K). Si la red se pone lenta, el reproductor baja de calidad para no detenerse y vuelve a subir cuando se estabiliza.
- 🩹 **Relay más resistente:** un segmento o una lista que se cuelga se reintenta en vez de cortar el canal, y las tandas de anuncios ya no congelan la imagen.
- 🪪 **Identidad más precisa:** un canal con el mismo nombre que uno de tus guías de proveedor se reconoce solo, y su país impide que tome la guía de otro país.
- 🌐 **Panel en inglés completo**, incluidos los mensajes de progreso y de error del servidor.
- ⚡ **Encender o apagar un canal** se refleja al instante en Live TV.

---

## ✨ Características

- 📡 **Proveedor nativo de Live TV**: no necesitas un tuner M3U externo.
- 🔀 **Cinco tipos de canal** (Directo, FAST, Extraído, Xtream Codes y STBEmu), configurables canal por canal.
- 🔑 **Tokens automáticos**: sigue redirecciones, iframes y `.m3u8` embebidos en páginas, y renueva el token antes de que caduque o en cuanto el proveedor lo rechaza.
- 🛡️ **Fuentes de respaldo**: cada canal puede tener varias fuentes; si una cae, se usa la siguiente que esté viva.
- ⚡ **Sin transcodificar**: el relay reescribe el HLS y sirve los segmentos desde memoria.
- 📚 **Catálogo de proveedores**: Pluto TV, Plex, Tubi, Runtime, Canela TV, The Roku Channel, y tus cuentas Xtream Codes y STBEmu.
- 📺 **Guía EPG automática** a partir de la identidad de cada canal, más tus propias fuentes XMLTV.
- 🪪 **Identidad de canal** con iptv-org y tus guías de proveedor: país, `tvg-id`, logo y sitio web.
- 🎬 **Enriquecimiento TMDB opcional** para la guía.
- 📋 **Playlist M3U y guía XMLTV** para apps externas (VLC, IPTV Smarters…), siempre por el relay.
- 🧩 **Proxies por país** para catálogos o canales con geobloqueo.
- 🌐 **Panel en español e inglés**.

---

## ⚙️ Requisitos

| | |
|---|---|
| **Servidor** | Jellyfin 12.1 o superior |
| **Canales** | Direcciones HLS (`.m3u8`) o MPEG-TS, o cuentas de los proveedores del Catálogo |
| **TMDB** *(opcional)* | Clave de API gratuita de [themoviedb.org](https://www.themoviedb.org/settings/api) |
| **PostgreSQL** *(opcional)* | El plugin [PostgreSQL Database Provider](https://github.com/BORNIOS/Jellyfin-Database-Providers-Postgres); sin él, los datos se guardan en archivos JSON |

### Límites

- No reproduce **DASH (`.mpd`)**, **MP4 progresivo** ni contenido con **DRM** (Widevine, PlayReady, FairPlay). El relay trabaja con HLS y MPEG-TS.
- Los canales que pasan por el relay consumen ancho de banda de **subida** del servidor.
- Las APIs de los proveedores del Catálogo no son oficiales: si un proveedor cambia la suya, deja de funcionar hasta que se actualice el plugin.

---

## 🚀 Instalación

### Desde el repositorio (recomendado)

1. En Jellyfin ve a **Panel → Avanzado → Repositorios de plugins** y añade:

   ```
   https://raw.githubusercontent.com/BORNIOS/JellyTuner/main/manifest.json
   ```
2. En **Catálogo**, busca **JellyTuner** e instálalo.
3. Reinicia Jellyfin y abre **Panel → Plugins → JellyTuner**.

### Manual

1. Descarga el ZIP de la última versión en [**Releases**](https://github.com/BORNIOS/JellyTuner/releases).
2. Extráelo en una carpeta `JellyTuner` dentro del directorio de plugins (`/config/plugins/` en Docker, `%LOCALAPPDATA%\jellyfin\plugins\` en Windows).
3. Reinicia Jellyfin.

---

## 🏁 Primeros pasos

1. **Añade canales**: a mano en la pestaña **Canales** (pega la dirección y elige el tipo), o desde **Catálogo** (proveedores gratuitos o tus cuentas).
2. **Sincroniza la guía** en **Guía EPG**. La guía automática busca sola la programación de los canales que puede identificar.
3. Abre **Live TV** en cualquier cliente de Jellyfin.

### Pestañas del panel

| Pestaña | Qué hay |
|---|---|
| **Resumen** | Estado general, verificación de salud, acceso rápido a la playlist y la guía, diagnóstico y registro |
| **Canales** | Tabla de canales y editor: tipo, fuentes de respaldo, logo, `tvg-id`, país, categoría, cabeceras, identidad y guía propia |
| **Catálogo** | Proveedores gratuitos y tus cuentas Xtream Codes y STBEmu, para elegir qué importar |
| **Guía EPG** | Fuentes XMLTV, sincronización y cobertura por canal |
| **Proxies** | Proxies por país y su estado |
| **Ajustes** | Integración con Live TV, URL pública, User-Agent, TMDB, guía automática, zona horaria, tareas y almacenamiento |

---

## 🔀 Tipos de canal

| Tipo | Cuándo usarlo | Qué hace el plugin |
|---|---|---|
| 🟢 **Directo** | La dirección ya es el stream final | Jellyfin la abre tal cual, sin pasar por el relay |
| 🔵 **FAST** | Canal público sin autenticación (y los importados de proveedores gratuitos) | Lo sirve por el relay, quita marcas de anuncio y recorta ventanas DVR enormes |
| 🟠 **Extraído** | La dirección es una página o gateway que entrega un `m3u8?token=…` | Sigue redirecciones e iframes, extrae el `m3u8` y mantiene vigente el token |
| 🟣 **Xtream Codes** | Canal de una cuenta Xtream | Lo sirve por el relay HLS con una sola conexión a la cuenta |
| 🟤 **STBEmu** | Canal de un portal MAC | Pide un enlace por conexión y mantiene el latido del portal |

En una fuente **Extraído** puedes marcar **Token de sesión** cuando el token vale horas: el plugin lo resuelve una vez y lo comparte entre todos los clientes. Cualquier fuente puede tener un **país de salida**, y entonces se descarga por un proxy de ese país.

---

## 📡 Cómo llegan los canales a tus clientes

- **Directo** se entrega con la dirección del proveedor: Direct Play real, sin relay.
- Todo lo demás pasa por el **relay** de JellyTuner, que reescribe la lista HLS y sirve los segmentos desde memoria. Así el token queda ligado a la IP del servidor, los anuncios se limpian y varios clientes comparten **una sola conexión** al proveedor por canal.
- Un canal **Directo** con país de salida o con una ventana DVR de horas también pasa por el relay.

### Playlist para apps externas

| Recurso | URL |
|---|---|
| Playlist | `https://tu-servidor/JellyTuner/m3u?key=<RelayKey>` |
| Guía | `https://tu-servidor/JellyTuner/epg.xml` |

La playlist nunca contiene las direcciones de los proveedores: todos los canales salen por el relay. En **Resumen → Acceso rápido** hay botones para copiar ambas URLs. La `RelayKey` funciona como una contraseña: no la compartas.

---

## 📚 Catálogo de proveedores

La pestaña **Catálogo** importa canales gratuitos directamente de cada proveedor, con su logo, su categoría y su guía:

| Proveedor | Notas |
|---|---|
| **Pluto TV** | Catálogo según el país de la IP |
| **Plex** | Canales gratuitos con token anónimo |
| **Tubi** | El catálogo cambia mucho según el país |
| **Runtime** | Canales de cine y series |
| **Canela TV** | Canales en español; catálogo distinto en Latinoamérica y en Estados Unidos |
| **The Roku Channel** | Solo se ofrecen los canales sin DRM; la primera consulta tarda porque se comprueba cada canal |

- Si un canal del catálogo coincide con uno que ya tienes, puedes añadirlo como **fuente de respaldo** de ese canal en vez de duplicarlo.
- El canal importado no guarda una dirección con token: el plugin pide una vigente cada vez que se abre.
- **Geobloqueo:** cada proveedor decide su catálogo por la IP que pregunta. Por defecto es la del servidor; con *Consultar los catálogos desde* puedes usar un proxy de otro país, y los canales importados se siguen descargando por ese proxy.

### Cuentas Xtream Codes y STBEmu

Con **Agregar proveedor** registras una cuenta **Xtream Codes** (servidor, usuario y contraseña) o un portal **STBEmu** (dirección y MAC). Como sus catálogos son enormes, se recorren por **categoría**.

- **Una conexión por canal, no por espectador:** todos los que ven el mismo canal comparten la conexión del relay.
- **La salud respeta tu límite de conexiones:** si la cuenta está llena o a una de llenarse, el canal no se prueba y conserva su estado.

---

## 🪪 Identidad de los canales

Cada canal puede identificarse en la [base pública de iptv-org](https://github.com/iptv-org/database) o en las listas de canales de tus guías de proveedor. Con la identidad, el plugin **completa lo que le falta** al canal (país, `tvg-id`, logo, sitio web) sin tocar lo que escribiste.

- **Buscar identidad**, en la ficha del canal, propone candidatos para que elijas.
- **Completar identidad y logos**, en la pestaña Canales y antes de cada sincronización de la guía, aplica solo coincidencias exactas e inequívocas. Si un nombre existe en varios países y el canal no tiene país, no adivina.
- Una identidad que confirmaste a mano no se reemplaza.

---

## 🗓️ Guía EPG

En cada sincronización, la guía se arma combinando varias fuentes: por canal se elige la que mejor lo cubre y las demás rellenan los huecos.

- **Guía automática** *(activa por defecto)*: a partir de la identidad de cada canal, descarga las guías XMLTV públicas de sus países y las filtra a tus canales.
- **Guías de proveedor**: los canales del Catálogo traen la guía de su proveedor.
- **Tus fuentes XMLTV** y una **guía propia por canal** (una URL de guía o una página web con receta).
- **TMDB** *(opcional)*: completa título, sinopsis y año de los programas.

La pestaña **Guía EPG** muestra la cobertura de cada canal y qué fuente fue la principal.

---

## 💾 Almacenamiento

Canales, proxies y fuentes EPG se guardan en **PostgreSQL** si está instalado el [PostgreSQL Database Provider](https://github.com/BORNIOS/Jellyfin-Database-Providers-Postgres), o en **archivos JSON** si no. Se elige en **Ajustes → Almacenamiento**; el modelo de datos está en [docs/SCHEMA.md](docs/SCHEMA.md).

---

## ❓ Preguntas frecuentes

<details>
<summary><b>¿Cómo pongo el panel en inglés?</b></summary>

El panel sigue el idioma de visualización de tu usuario de Jellyfin (**Configuración → Pantalla → Idioma de visualización**); cualquier idioma que no sea español lo muestra en inglés. Para forzarlo sin cambiar tu usuario, añade `&jtlang=en` al final de la dirección de la página del plugin. Los nombres de las tareas programadas siguen el idioma del servidor.
</details>

<details>
<summary><b>¿Necesito un tuner M3U?</b></summary>

No. JellyTuner es un proveedor nativo de Live TV. La playlist M3U solo es para apps que no son Jellyfin.
</details>

<details>
<summary><b>¿Transcodifica o guarda el video?</b></summary>

No. Los segmentos pasan por memoria y no se re-codifican. Si Jellyfin transcodifica un canal, normalmente es porque el cliente no acepta el formato.

Cuando el proveedor ofrece varias calidades (canales FAST), el reproductor recibe las que llegan hasta 1080p y elige entre ellas según tu conexión: empieza por una ligera, sube cuando puede y baja si la red se pone lenta.
</details>

<details>
<summary><b>Un canal tiene varias fuentes, ¿cuál se usa?</b></summary>

La primera habilitada que esté viva. Si falla al abrirse, el plugin prueba la siguiente y recuerda la que funcionó.
</details>

<details>
<summary><b>Mi proveedor bloquea la IP del servidor.</b></summary>

Añade un proxy de otro país en **Proxies** y elígelo como **país de salida** en la fuente del canal.
</details>

<details>
<summary><b>¿Por qué no se reproduce un canal DASH, MP4 o con DRM?</b></summary>

El relay solo trabaja con HLS y MPEG-TS, y el contenido con DRM no se puede descifrar.
</details>

---

## 🧑‍💻 Desarrollo

```bash
dotnet build Jellyfin.Plugin.JellyTuner.sln -c Release

# Pruebas de regresión (relay HLS, guías, proveedores, traducciones)
dotnet run --project tests/JellyTuner.HlsRegression -c Release -p:RunAnalyzers=false

# Con comprobación contra los servicios reales (necesita red)
dotnet run --project tests/JellyTuner.HlsRegression -c Release -p:RunAnalyzers=false -- --live
```

El panel se escribe en piezas en `Jellyfin.Plugin.JellyTuner/Configuration/Page/` y se une en `configPage.html` al compilar. El texto fuente está en español y las traducciones al inglés viven en `i18n.js`; las pruebas fallan si un texto del panel o un mensaje del servidor queda sin traducir.

---

## 📄 Licencia

**GPL-3.0**. Consulta [`LICENSE`](LICENSE).

> JellyTuner no está afiliado a Jellyfin, iptv-org, TMDB ni a ninguno de los proveedores mencionados. Úsalo solo con contenidos a los que tengas derecho a acceder.
