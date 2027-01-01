# ThreadPilot ✈️

[English](README.md) · [Italiano](README.it.md) · [Deutsch](README.de.md) · **Español** · [Português (Brasil)](README.pt-BR.md)

**Control gratuito y de código abierto de la planificación de la CPU en Windows 11: CPU Sets, prioridades y reglas guardadas, sin límites ni avisos molestos.** Pensado para las CPU donde la planificación importa: Intel híbridas y AMD X3D / multi-CCD.

**[Descargar la última versión](https://github.com/PrimeBuild-pc/ThreadPilot/releases/latest)**

![Página de procesos en tema oscuro y claro](assets/screenshots/overview-themes.png)

## ¿Qué es ThreadPilot?

Un centro de control de procesos para Windows 11: CPU Sets y afinidad, prioridad de CPU, memoria y E/S, modo de eficiencia, planes de energía, ubicación de las interrupciones de los dispositivos y reglas guardadas que se aplican al iniciar un proceso. Aplica los controles que eliges y muestra el resultado; no es una superposición de rendimiento.

## Por qué usarlo

- Gratuito y de código abierto (AGPL-3.0): sin versión de pago ni limitaciones.
- Hecho para CPU modernas: CPU Sets a partir de la topología real (núcleos P/E de Intel, CCD y grupos L3 de AMD), grupos de procesadores y más de 64 CPU.
- Mide en lugar de adivinar: graba dos pruebas con Intel PresentMon y compara FPS, 1% low y P99 antes de conservar un cambio.
- Cada cambio es visible y reversible: registro de Actividad, **Deshacer el último cambio**, y Game Boost lo restaura todo al cerrar el juego.
- Ligero (en la bandeja: menos del 0,1% de un núcleo y hasta 22 MB de working set de media (picos de hasta 45 MB)) y sin telemetría ([privacidad](docs/PRIVACY.md)), 20 idiomas, actualizaciones con WinGet y Chocolatey.

ThreadPilot nació como alternativa de código abierto a [Process Lasso](https://bitsum.com/), una herramienta madura con una trayectoria mucho más larga.

## Funciones

- **Procesos:** lista en vivo con filtros; prioridad, prioridad de memoria y E/S, modo de eficiencia (EcoQoS) y selección de núcleos. La prioridad Alta avisa y Tiempo real está bloqueada.
- **Procesos a revisar** (desactivado de forma predeterminada): marca con un icono los procesos llamativos y explica los motivos. Se comprueba solo en tu PC; no es un antivirus y no bloquea nada.
- **Máscaras de CPU:** selecciones de núcleos reutilizables, aplicables también al juego en primer plano con un atajo global.
- **Reglas:** guarda la configuración de un proceso y aplícala al iniciarlo; cambia de plan de energía cuando ciertas aplicaciones se abren o se cierran.
- **Planes anti-stutter:** un clic copia el plan activo y mantiene el procesador al 100% sin core parking, para un juego concreto ([ventajas e inconvenientes](docs/anti-stutter.md)).
- **Game Boost** (desactivado de forma predeterminada): mantiene el juego en los mejores núcleos, aparta las aplicaciones en segundo plano y lo restaura todo al cerrarlo.
- **Interrupciones y latencia:** mide qué núcleo soporta el trabajo de los controladores y cuál lo provoca, y mueve las interrupciones de los dispositivos, siempre con opción de restaurar.
- **Diagnóstico:** informe de ajustes de juego y comparación de dos capturas, con el nombre del proceso o controlador que ocupaba la CPU durante un tirón.
- **Bandeja y atajos:** inicio con Windows en la bandeja, menú y atajos globales.
- **Línea de comandos:** `tp` hace desde el terminal todo lo que hace la ventana ([docs/cli.md](docs/cli.md)).

## Instalación

| Canal | Comando o enlace |
|---|---|
| WinGet | `winget install --id PrimeBuild.ThreadPilot -e` |
| Chocolatey | `choco install threadpilot` |
| GitHub | [Última versión](https://github.com/PrimeBuild-pc/ThreadPilot/releases/latest): `Setup.exe` (instalador) o `Portable.zip` |

Las versiones aún no están firmadas: compara el archivo con `SHA256SUMS.txt` de la misma versión (`Get-FileHash <file> -Algorithm SHA256`).

**Requisitos:** Windows 11 (compilación 22000+) y permisos de administrador.

**Desinstalación:** con el instalador, desde Configuración → Aplicaciones → Aplicaciones instaladas; con la versión portátil, ejecuta `uninstall.bat`. Detalles en [solución de problemas](docs/TROUBLESHOOTING.md#uninstall-details).

## Línea de comandos (`tp`)

```powershell
tp status                                   # ¿está ThreadPilot en ejecución?
tp process list --sort cpu --top 10         # procesos más activos
tp process set cyberpunk2077 --priority high --affinity "P-cores" --dry-run
tp powerplan set "Ultimate Performance"
tp gameboost on
```

La lectura funciona en cualquier terminal; **los cambios requieren un terminal de administrador**.

## Preguntas frecuentes

**SmartScreen me avisa al instalar. ¿Es seguro?** Las versiones no están firmadas hasta que se active la firma de SignPath. Comprueba el SHA-256 y usa **Más información → Ejecutar de todas formas**. La CI compila cada versión a partir de este código público.

**¿Por qué necesita permisos de administrador?** Para cambiar la configuración de otros procesos.

**¿Puede banearme un anti-cheat?** Usa API estándar de Windows y no inyecta nada. No elude anti-cheats ni procesos protegidos, y no se ha probado contra sistemas anti-cheat concretos. Si las reglas de un juego prohíben tocar su proceso, no lo hagas.

**¿Cómo deshago un cambio?** **Deshacer el último cambio** en la página de Procesos, desactiva la regla en Reglas o apaga Game Boost en Ajustes.

**¿Sigue funcionando con ThreadPilot cerrado?** No. Las reglas solo se aplican mientras está en ejecución: déjalo en la bandeja con el inicio automático.

## Más

La galería, la compilación desde el código, la arquitectura y cómo contribuir están en el [README en inglés](README.md). Licencia [AGPL-3.0](LICENSE).
