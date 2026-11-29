# Tibiantislyzer

Companion app **100% passivo** inspirado no [Tibialyzer](https://github.com/Mytherin/Tibialyzer), escrito em **C# (.NET 10 / WinForms)** para baixo consumo de memória (~30 MB RAM) e adaptado ao cliente real do **Tibiantis (Tibia 7.72)**.

> **Nota:** Diferente do Tibialyzer original (que lia memória RAM), o Tibiantislyzer **não lê memória do processo, não injeta DLL e não envia cliques ou teclas**. Toda a leitura é feita de forma passiva via captura de imagem da janela (`PrintWindow`/`BitBlt`), templates pixel-exact da fonte do cliente e OCR nativo do Windows (`Windows.Media.Ocr`).

## Funcionalidades

- **HUD Overlay inteligente (Hunt & Treino)**:
  - Aparece automaticamente **apenas quando o Tibiantis está em foco** (oculta no Alt+Tab; configurável), com opacidade ajustável, modo **Compacto** e modo **Click-Through** (`WS_EX_TRANSPARENT`).
  - **Modo Hunt**: barras de HP/Mana com números exatos, barra de **Level + % + XP faltando + ETA**, **XP/h**, XP total, Loot, Supplies, Lucro (`+gp/h`), **Monstros Mortos** e **Principais Loots**.
  - **Modo Treino**: barras de progresso de **Ataque (Melee/Distance)**, **Shielding** e **Magic Level** com nível exato, `%` restante, ganho na sessão, ritmo real (`%/h`), ETA pro próximo skill, **Alvo na Battle List**, **Comida/Regeneração**, **Anti-Idle** e destaque de **Mana pronta (`EXURA`)**.
  - Alternância rápida entre Hunt e Treino pelo botão no topo, pelos botões das abas ou com **duplo clique no cabeçalho do overlay**.
- **Hunt Analyser (adaptado ao 7.4 sem Server Log)**:
  - **XP, XP/h, Kills e Level Up**: lidos diretamente do número de *Experience* na janela **Skills** via fonte bitmap pixel-exact (100% de precisão), com inferência de criaturas pela tabela de XP do 7.4.
  - **Scanner automático de *Look* (`You see...`)**: detecta o texto verde `#00F000` no centro da tela (inclusive runas no formato 7.4 `"adura vita"-spell`), abre popup de **Price Check** com NPC comprador/peso e opcionalmente soma direto no Loot.
  - **Contador automático da Backpack de Gold**: escaneia os slots 32×32 da sua Backpack de Gold aberta e soma os GPs automaticamente.
  - **Barra de Loot Rápido** de 1 clique adaptada aos monstros que você está caçando + exportação da hunt em JSON.
- **Timers passivos de Luz, Magias e Anéis (7.4)**:
  - Contagem regressiva no overlay para `utevo lux`, `utevo gran lux`, `utevo vis lux`, `Tocha`, `utamo vita`, `utana vid`, `utani hur`, `utani gran hur`, `Life Ring`, `Ring of Healing`, `Time Ring`, `Stealth Ring`, `Energy Ring` e `Skill Ring`.
  - Inicia/sincroniza automaticamente ao detectar a magia no *Default Chat*, ao dar *Look* em um anel equipado (`"has X minutes left"`), por clique na aba **Timers** ou escutando passivamente sua hotkey `F1`–`F12` no Tibiantis (sem enviar nenhum input).
  - Alerta visual (dourado nos últimos segundos, vermelho `RENOVAR!` ao acabar), sonoro e popup não-intrusivo.
- **Popups & Auto-Screenshot**: notificações não-intrusivas (`WS_EX_NOACTIVATE`) para Rare Loot, Price Check e Level Up, com som e auto-screenshot em `screenshots/`.
- **Wiki & Calculadoras 7.4**: busca de criaturas e itens autênticos 7.4 (Sam, Blue/Green Djinn, etc.), preços customizados em `custom_prices.json` e calculadoras de Level, Magic Level e Skills.

## Requisitos

- Windows 10/11
- [.NET 10 SDK](https://dotnet.microsoft.com/) (ou runtime Windows Desktop)
- Pacote de idioma `en-US` instalado no Windows para o OCR nativo (opcional, usado no *Look Price Check* e *Default Chat*)

## Como rodar

```powershell
dotnet run --project src/Tibiantislyzer/Tibiantislyzer.csproj
```

Ou compile em Release:

```powershell
dotnet build Tibiantislyzer.slnx -c Release
```

## Calibração rápida (1ª vez)

1. Abra a aba **Calibração & Alertas** e selecione a **Janela do Tibiantis** (passo 1).
2. Calibre as barras de **Vida (HP)**, **Mana (MP)** e o número de **Experience** na janela *Skills* (passos 2–4).
3. *(Opcional)* Calibre o **Default Chat** (passo 5) e a **Backpack de Gold** (passo 6) para contagem automática de GP.
4. *(Para Modo Treino)* Abra a aba **Treino** e clique nas barras de **Ataque**, **Shielding**, **Magic Level** e na área da **Battle List**.
