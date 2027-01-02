# ThreadPilot ✈️

[English](README.md) · [Italiano](README.it.md) · [Deutsch](README.de.md) · [Español](README.es.md) · **Português (Brasil)**

**Controle gratuito e de código aberto do agendamento da CPU no Windows 11: CPU Sets, prioridades e regras salvas, sem limites nem avisos insistentes.** Feito para CPUs em que o agendamento importa: Intel híbridas e AMD X3D / multi-CCD.

**[Baixar a versão mais recente](https://github.com/PrimeBuild-pc/ThreadPilot/releases/latest)**

![Página de processos nos temas escuro e claro](assets/screenshots/overview-themes.png)

## O que é o ThreadPilot?

Uma central de controle de processos para Windows 11: CPU Sets e afinidade, prioridade de CPU, memória e E/S, modo de eficiência, planos de energia, posicionamento de interrupções de dispositivos e regras salvas aplicadas quando um processo inicia. Ele aplica os controles que você escolhe e mostra o resultado; não é um overlay de desempenho.

## Por que usar

- Gratuito e de código aberto (AGPL-3.0): sem versão paga nem limitações.
- Feito para CPUs modernas: CPU Sets a partir da topologia real (núcleos P/E da Intel, CCDs e grupos L3 da AMD), grupos de processadores e mais de 64 CPUs.
- Meça em vez de adivinhar: grave duas execuções com o Intel PresentMon e compare FPS, 1% low e P99 antes de manter uma mudança.
- Toda mudança é visível e reversível: registro de Atividade, **Desfazer última alteração**, e o Game Boost restaura tudo quando o jogo fecha.
- Leve (na bandeja: menos de 0,1% de um núcleo e até 22 MB de working set em média (picos de até 45 MB)) e sem telemetria ([privacidade](docs/PRIVACY.md)), 20 idiomas, atualizações via WinGet e Chocolatey.

O ThreadPilot começou como uma alternativa de código aberto ao [Process Lasso](https://bitsum.com/), uma ferramenta madura com uma trajetória bem mais longa.

## Recursos

- **Processos:** lista em tempo real com filtros; prioridade, prioridade de memória e E/S, modo de eficiência (EcoQoS) e seleção de núcleos. A prioridade Alta avisa e Tempo real é bloqueada.
- **Processos para verificar** (desativado por padrão): marca com um ícone os processos que chamam atenção e explica os motivos. A verificação é feita só no seu PC; não é um antivírus e não bloqueia nada.
- **Máscaras de CPU:** seleções de núcleos reutilizáveis, também aplicáveis ao jogo em primeiro plano com um atalho global.
- **Regras:** salve a configuração de um processo e aplique-a quando ele iniciar; troque o plano de energia quando certos apps abrirem ou fecharem.
- **Planos anti-stutter:** um clique copia o plano ativo e mantém o processador em 100% sem core parking, para um jogo específico ([prós e contras](docs/anti-stutter.md)).
- **Game Boost** (desativado por padrão): mantém o jogo nos melhores núcleos, afasta os apps em segundo plano e restaura tudo ao fechar.
- **Interrupções e latência:** meça qual núcleo carrega o trabalho dos drivers e qual driver o causa, e mova as interrupções dos dispositivos, sempre com opção de restaurar.
- **Diagnóstico:** relatório de configurações de jogos e comparação de duas capturas, com o nome do processo ou driver que ocupava a CPU durante uma engasgada.
- **Bandeja e atalhos:** inicia com o Windows na bandeja, com menu e atalhos globais.
- **Linha de comando:** o `tp` faz pelo terminal tudo o que a janela faz ([docs/cli.md](docs/cli.md)).

## Instalação

| Canal | Comando ou link |
|---|---|
| WinGet | `winget install --id PrimeBuild.ThreadPilot -e` |
| Chocolatey | `choco install threadpilot` |
| GitHub | [Versão mais recente](https://github.com/PrimeBuild-pc/ThreadPilot/releases/latest): `Setup.exe` (instalador) ou `Portable.zip` |

As versões ainda não são assinadas: compare o arquivo com o `SHA256SUMS.txt` da mesma versão (`Get-FileHash <file> -Algorithm SHA256`).

**Requisitos:** Windows 11 (build 22000+) e direitos de administrador.

**Desinstalação:** com o instalador, em Configurações → Aplicativos → Aplicativos instalados; na versão portátil, execute `uninstall.bat`. Detalhes em [solução de problemas](docs/TROUBLESHOOTING.md#uninstall-details).

## Linha de comando (`tp`)

```powershell
tp status                                   # o ThreadPilot está em execução?
tp process list --sort cpu --top 10         # processos mais ativos
tp process set cyberpunk2077 --priority high --affinity "P-cores" --dry-run
tp powerplan set "Ultimate Performance"
tp gameboost on
```

A leitura funciona em qualquer terminal; **alterações exigem um terminal de administrador**.

## Perguntas frequentes

**O SmartScreen me avisa ao instalar. É seguro?** As versões não são assinadas até a assinatura SignPath estar ativa. Confira o SHA-256 e use **Mais informações → Executar assim mesmo**. A CI compila cada versão a partir deste código público.

**Por que precisa de direitos de administrador?** Para alterar configurações de outros processos.

**Posso ser banido por um anti-cheat?** Ele usa APIs padrão do Windows e não injeta nada. Não contorna anti-cheat nem processos protegidos, e não foi testado contra sistemas anti-cheat específicos. Se as regras de um jogo proíbem mexer no processo, não mexa.

**Como desfaço uma alteração?** **Desfazer última alteração** na página Processos, desative a regra em Regras ou desligue o Game Boost em Ajustes.

**Continua funcionando com o ThreadPilot fechado?** Não. As regras só valem enquanto ele está em execução: deixe-o na bandeja com o início automático.

## Mais

Galeria, compilação a partir do código, arquitetura e contribuição estão no [README em inglês](README.md). Licença [AGPL-3.0](LICENSE).
