# AC-MAXTraffic

Controlador ao vivo de tráfego para o modo **Free Roam (Single Player)** do **Assetto Corsa EVO**.

> **Aviso importante:** Este aplicativo foi feito exclusivamente para **Single Player Free Roam**. **Não utilize em sessões online multiplayer.** Nenhuma alteração é feita nos arquivos do jogo em disco — tudo ocorre em memória (RAM) e é 100% reversível com um clique em **Reset Stock** ou ao fechar o jogo.

---

## 1. Motivação

A Kunos Simulazioni liberou o modo **Free Roam** no Assetto Corsa EVO na região de Eifel — a experiência de direção, mapa e ambientação estão excelentes, mas o tráfego nativo vem muito restrito (~16 a 22 carros ativos mesmo no perfil *Medium/High*), deixando estradas e rodovias vazias.

O **AC-MAXTraffic** nasceu para desbloquear o potencial real do sistema de tráfego já presente no motor do jogo, permitindo desde uma Eifel mais movimentada (50 carros) até um engarrafamento completo de até **125 carros simultâneos** (teto físico do pool de 128 *awareness slots* do motor) — ajustável **em tempo real enquanto você dirige**, sem reiniciar o jogo.

---

## 2. O que exatamente ele muda

O **AC-MAXTraffic** **não edita** `AssettoCorsaEVO.exe` nem `content.kspkg` em disco. Ao iniciar, ele usa um **auto-scanner dinâmico de PE64** (`Services/ExeFlagScanner.cs`) que localiza automaticamente as 28 flags Abseil (`ABSL_FLAG`) do `TrafficManager.cpp` e os pontos de controle de spawn diretamente no binário — o que mantém o app compatível mesmo após atualizações da Kunos.

### Variáveis de controle ajustadas em RAM
| Flag interna do ACE | Padrão Kunos | O que o AC-MAXTraffic faz |
| --- | --- | --- |
| `traffic_stress_cars` | `0` (off) | Define o alvo direto de carros simultâneos (`1–125`), ignorando os tetos locais conservadores e respeitando o limite seguro de 128 *awareness slots* do motor. |
| `traffic_max_total_cars` | `80` | Escalado automaticamente conforme o alvo escolhido. |
| `traffic_meters_per_car` | `50.0 m` | Reduzido proporcionalmente para manter densidade alta mesmo em estradas secundárias. |
| `traffic_min_local_cars` | `0` | Elevado conforme o preset para estradas menores não ficarem vazias. |
| `traffic_test_speed_spread` | `0.0` | Ajustável de `0%` a `±45%` — cria variação real de velocidade entre os veículos de IA, incentivando ultrapassagens e trocas de faixa naturais. |
| `traffic_lane_changes` | `true` | Liga/desliga trocas de faixa e ultrapassagens da IA. |
| `traffic_rage` | `true` | Liga/desliga reações de tráfego bloqueado (buzina e sinal de luz alta). |
| `traffic_debug_log` | `false` | Ativa a telemetria de contagem (`[traffic] t=... cars=X stopped=Y`, 1 linha/s) para alimentar o contador **LIVE CARS** no topo do app. |

---

## 3. Explicação técnica das alterações de Spawn

Nos testes ao vivo, descobrimos que **apenas aumentar `traffic_stress_cars` não era suficiente** para passar de ~20–55 carros. Analisando `TrafficManager::Update` e `TrafficSpawner::Spawn`, identificamos os **3 gargalos de spawn** que o **Traffic Jam Mode** desbloqueia de forma 100% reversível:

1. **Fast Spawn Fill (`spawn_delay` → `0.05s/carro`)**
   - Ao entrar no Free Roam, o ACE usa um *spawn boost* rápido (`0.05s/carro`) apenas até atingir 80% do cap local (ex.: 16 de 20 carros no *Medium*). Depois disso, cai para um `spawn_delay` lento.
   - O **Traffic Jam Mode** mantém a taxa de `0.05s/carro` até atingir o alvo configurado (preenchendo 100+ carros em poucos segundos).
2. **Close-Range Spawn (`spawn_radius_min` → `150 m`)**
   - Assim que o boost inicial termina, o motor troca o raio mínimo de spawn de `150 m` (`spawn_boost_radius_min`) para `spawn_radius_min` (um anel externo estreito bem longe do jogador), onde poucos trechos de estrada ficam elegíveis.
   - Mantendo o raio mínimo em `150 m`, o spawner consegue popular as estradas próximas ao redor do jogador continuamente.
3. **Tight Spawn Spacing (`12 m` de separação mínima)**
   - Dentro de `TrafficSpawner::Spawn`, o motor rejeita qualquer ponto de spawn que esteja muito próximo de outro carro existente (`Tried but failed to spawn car`). Em estradas comuns, após 20–55 carros, quase todos os pontos candidatos eram rejeitados.
   - Reduzindo a separação mínima de spawn para **`12.0f` (12 metros ≈ 2,5 carros)** — reaproveitando uma constante `12.0f` do próprio `.rdata` sem precisar de *code cave* — os carros continuam nascendo sem sobreposição, mas agora conseguem atingir **100–125 carros** em engarrafamento real.
4. **Clear / Respawn nativo (ao trocar para presets menores)**
   - O ACE só remove carros existentes quando você se afasta além de `despawn_radius`. Por isso, ao reduzir de `125` para `50` ou `Stock`, os carros já presentes continuariam na pista.
   - O botão **Clear / Respawn** (acionado automaticamente quando você escolhe um preset menor ou **Reset Stock**) pulsa por ~250 ms o desvio nativo de `despawn_radius` — fazendo o próprio motor limpar todos os veículos com segurança (liberando *awareness slots*, física, malhas e áudio) e renascer imediatamente no novo alvo.

---

## 4. Por que C# / .NET 10 WPF?

- **Zero dependências para o usuário final**: gera um executável nativo Windows (`AC-MAXTraffic.exe`) sem janela de console, sem Python/Node/venv.
- **Win32 P/Invoke nativo e tipado**: chamadas diretas a `OpenProcess`, `ReadProcessMemory`, `WriteProcessMemory`, `VirtualProtectEx` e `CreateToolhelp32Snapshot` com controle exato de bytes e restauração garantida em blocos `try/finally`.
- **Alta performance no scanner PE64**: usando `Span<byte>` e `BinaryPrimitives`, o scanner analisa o `AssettoCorsaEVO.exe` (~112 MB) em menos de 0,5 segundo e armazena o resultado em `flag_cache.json` (invalidado automaticamente quando o executável muda de tamanho ou data após um update da Kunos).
- **UI leve e nativa**: WPF em tema escuro inspirado em telemetria de sim-racing, janela compacta (`780 × 510`) sem barras de rolagem.

---

## 5. Possíveis impactos na performance (precisa medir!)

> **Observação inicial:** Nos testes iniciais com até **125 carros simultâneos** (`cars=125 stopped=88`), **não foi notado impacto perceptível de FPS**. Ainda assim, **é necessário medir formalmente** em diferentes configurações de hardware (CPU/GPU, 1080p/4K/Triples/VR) usando métricas de *frametime* (média, 1% low e 0.1% low).

### Por que o impacto tende a ser baixo
- Os carros de tráfego do ACE rodam em um modelo **cinemático leve** (modelo de bicicleta sobre splines de estrada) e só ativam física completa ao colidir com o jogador.
- O motor limita quantos veículos próximos usam iluminação/cones completos (`num_cars_full_lights`) e usa malhas otimizadas de tráfego (`OW_car_*`).

### Onde pode haver impacto (pontos a medir)
- **CPU (thread de gameplay / IA)**: 125 carros aumentam as checagens de conflito no `AwarenessSystem`, decisões de ultrapassagem e *raycasts* de aderência ao solo (`traffic_ground_snap`), especialmente em cruzamentos congestionados.
- **GPU / Draw Calls & VRAM**: mais veículos visíveis simultaneamente aumentam *draw calls* e sombras (`vehicleShadowQuality` e `vehicleLevelOfDetail`), com maior peso à noite (faróis), em chuva ou em VR.
- **Sugestão de teste**: compare *Stock (~20)* vs *Lively Eifel (50)* vs *Rush Hour (80)* vs *Max Engine Cap (125)* com PresentMon / CapFrameX / MSI Afterburner no mesmo trecho de Eifel.

---

## 6. Como rodar

### Opção A — Usando o Release pronto (mais fácil)
1. Baixe o `.zip` mais recente na aba **Releases** do GitHub e extraia em qualquer pasta.
2. Execute `AC-MAXTraffic.exe` (ou `Launch_AC-MAXTraffic.cmd`).
3. Abra o **Assetto Corsa EVO** e entre no **Free Roam (Single Player)**.
4. Escolha um preset (*Lively Eifel 50*, *Rush Hour 80*, *Autobahn Jam 105* ou *Max Engine Cap 125*) e clique em **APPLY LIVE TO ACE** (ou deixe marcado **Auto-apply when ACE starts**).
   - Opcional: clique em **Launch via Steam** para iniciar o jogo via `steam.exe -applaunch 3058630` já com as flags de linha de comando.
   - Para voltar ao comportamento original a qualquer momento, clique em **Reset Stock**.

### Opção B — Compilando do código-fonte
Pré-requisito: [.NET 10 SDK](https://dotnet.microsoft.com/download) no Windows.

```powershell
git clone https://github.com/fonsecajr/AC-MAXTraffic.git
cd AC-MAXTraffic
dotnet build AC-MAXTraffic.csproj -c Release
.\Launch_AC-MAXTraffic.cmd
```

---

## 7. Playbook — Como reproduzir este projeto com Gemini 4 Neon

Este projeto foi investigado, desenvolvido, depurado ao vivo e refinado em uma única sessão iterativa usando o **Gemini 4 Neon**. Abaixo está o playbook completo para reproduzir esse fluxo em qualquer recurso ou simulação semelhante:

### Passo 1 — Reconhecimento do ambiente e logs
- Apontar o agente para a pasta de dados do jogo (`Saved Games\ACE`) e para o workspace vazio.
- Inspecionar os logs mais recentes (`Logs/log-*.txt`) para descobrir:
  - Caminho real do executável (`AssettoCorsaEVO.exe`).
  - Mensagens do subsistema de interesse (`Traffic Options`, `Viewer 0 joined: spawn boost for 20s`, `cap 20`).
  - Arquivos de configuração binários (`GameModes/free_roam.freeroamoptions` em protobuf).

### Passo 2 — Descoberta de símbolos, descritores e flags no binário
- Extrair strings e descritores protobuf embutidos no executável (`FreeRoamOptions`, `TrafficParams`, `TrafficSettings`) para entender os parâmetros reais do motor sem adivinhação.
- Localizar as strings de `TrafficManager.cpp` e identificar o padrão de registro de `ABSL_FLAG` (Google Abseil Flags) no `.text` via `lea` relativo a `RIP`, extraindo automaticamente nome, tipo (`bool`, `int32`, `double`), valor padrão e RVA de cada uma das 28 flags.

### Passo 3 — Protótipo funcional com Auto-Scanner dinâmico
- Em vez de endereços fixos que quebram a cada hotfix, implementar um parser PE64 (`ExeFlagScanner.cs`) que descobre todos os RVAs dinamicamente e salva em cache por `(FileSize, LastWriteUtc)`.
- Construir a ponte de memória (`AceMemoryBridge.cs`) com leitura/escrita verificada e uma UI WPF limpa.

### Passo 4 — Teste ao vivo e depuração orientada a evidências (loop iterativo)
Este foi o passo decisivo — testar no jogo real e deixar os logs guiarem cada descoberta:
1. **Sintoma 1**: Flags de lançamento direto não aplicavam → **Causa**: Steam reinicia o jogo quando lançado fora do cliente → **Solução**: lançar via `steam.exe -applaunch 3058630`.
2. **Sintoma 2**: `LIVE CARS` ficava `--` mesmo com `traffic_debug_log = 1` → **Causa**: `DumpDebugLog` registrava em nível `debug (1)`, filtrado pelo `spdlog` em release → **Solução**: promover o nível do log de resumo para `info (2)` (1 linha/s).
3. **Sintoma 3**: Contador ao vivo provou `cars=18..22` mesmo com `traffic_stress_cars = 125` em RAM → **Causa**: desmontando `TrafficManager::Update` e `TrafficSpawner::Spawn` (com Capstone), identificamos o `spawn_delay` lento após o boost e o `spawn_radius_min` estreito → **Solução**: *Fast Spawn Fill* (`0.05s`) + *Close Spawn Radius* (`150 m`).
4. **Sintoma 4**: Subiu para `55` carros, mas travou com `Tried but failed to spawn car` → **Causa**: distância mínima grande entre carros existentes em `TrafficSpawner::Spawn` (`0x17FA16E`) → **Solução**: redirecionar para constante `12.0f` do `.rdata` → **125 carros atingidos (`cars=125 stopped=88`)**.
5. **Sintoma 5**: Trocar de `125` para `50` mantinha os carros já existentes → **Causa**: despawn nativo só ocorre além de `despawn_radius` → **Solução**: pulso reversível de 250 ms no branch nativo de despawn (**Clear / Respawn**).

### Passo 5 — Corte de escopo e polimento de UX
- Remover da interface tudo que se mostrou redundante ou superado pelos controles principais, mantendo apenas **5 presets**, **2 sliders**, **4 toggles** e **Clear / Respawn** em uma janela compacta e direta.

---

## Licença

Distribuído sob a licença [MIT](LICENSE).
