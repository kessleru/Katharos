using System.Text.Json.Nodes;
using Avalonia.Platform;

namespace Katharos.App;

/// <summary>
/// O caminho único das telas até o motor. Leitura vai para o motor comum (como o usuário); mudança vai para o motor elevado (um pedido
/// de permissão do Windows por sessão). No modo exemplo (fotos e testes da interface) devolve dados fixos, no mesmo formato da API.
/// </summary>
public static class Servico
{
    public static bool Exemplo;
    /// <summary>No modo exemplo, quem grava os vídeos pode responder no lugar do motor (com eventos de progresso no tempo do vídeo).</summary>
    public static Func<string, object?, Action<string, JsonNode?>?, Task<JsonNode?>>? Simulador;
    public static Func<JsonNode?>? AgoraSimulado;
    static MotorComum? comum;
    static MotorElevado? elevado;
    // uma trava para cada motor: enquanto o Windows espera a resposta do pedido de permissão do motor de administrador (até 90 s),
    // as telas continuam lendo pelo motor comum em vez de ficarem "carregando" na mesma fila
    static readonly SemaphoreSlim abrindoComum = new(1, 1), abrindoElevado = new(1, 1);

    public static async Task<JsonNode?> Le(string metodo, object? p = null, Action<string, JsonNode?>? evento = null)
    {
        if (Exemplo) return Simulador != null ? await Simulador(metodo, p, evento) : DadosDeExemplo.Para(metodo);
        await abrindoComum.WaitAsync();
        MotorComum m;
        try { if (comum == null) { var c = await MotorComum.Abre(); c.Caiu += _ => { if (comum == c) comum = null; }; comum = c; } m = comum; }
        finally { abrindoComum.Release(); }
        Interlocked.Increment(ref pedindo);
        try
        {
            var r = await m.Pede(metodo, p, evento);
            Guarda(metodo, p, r);
            return r;
        }
        finally { Interlocked.Decrement(ref pedindo); ultimoPedido = DateTime.UtcNow; }
    }

    // RAM (5.0.0): com a janela minimizada e 5 min sem pedido nenhum, o motor comum fecha (e os PowerShell abertos dele junto). O
    // próximo pedido abre de novo, em ~1 s. O de administrador não entra aqui.
    static int pedindo;
    static DateTime ultimoPedido = DateTime.UtcNow;

    public static async Task FechaSeParado(bool janelaEscondida)
    {
        if (!janelaEscondida || Volatile.Read(ref pedindo) > 0 || (DateTime.UtcNow - ultimoPedido).TotalMinutes < 5) return;
        await abrindoComum.WaitAsync();
        MotorComum? c;
        try { c = comum; if (Volatile.Read(ref pedindo) > 0) return; comum = null; }
        finally { abrindoComum.Release(); }
        if (c == null) return;
        Registro.Escreve("motor parado há 5 min com a janela escondida: fechado (reabre no próximo pedido)");
        try { await c.DisposeAsync(); } catch (Exception e) { Registro.Escreve("fechar o motor parado: " + e.Message); }
    }

    // A última resposta de cada leitura: a tela abre na hora com ela e troca quando a resposta nova chega (sem "carregando" a cada
    // visita). As leituras de tela vão também para o disco (~/.katharos/cache/janela): na próxima abertura do Katharos, mesmo depois de
    // reiniciar o PC, a primeira tela já aparece com dado. O que é pergunta (perguntar) ou muda a cada segundo (agora) não vai.
    static readonly Dictionary<string, JsonNode?> guardados = new();
    static readonly HashSet<string> vaoParaODisco = new() { "inicio", "raiox_guardado", "historico", "sessoes", "sugestoes", "itens", "aplicado", "config_ler", "linha_de_base" };
    static string Chave(string metodo, object? p) => metodo + System.Text.Json.JsonSerializer.Serialize(p);
    public static string PastaCache => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".katharos", "cache", "janela");
    static string ArqDe(string chave) => Path.Combine(PastaCache, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(chave)))[..24].ToLowerInvariant() + ".json");

    public static JsonNode? Guardado(string metodo, object? p = null)
    {
        if (Exemplo) return null;
        string ch = Chave(metodo, p);
        lock (guardados) if (guardados.TryGetValue(ch, out var r)) return r?.DeepClone();
        if (!vaoParaODisco.Contains(metodo)) return null;
        try
        {
            var arq = ArqDe(ch);
            if (!File.Exists(arq)) return null;
            var d = JsonNode.Parse(File.ReadAllText(arq));
            // de outra versão do Katharos o formato pode ter mudado: melhor esperar a resposta nova
            if (d.S("versao") != Versao || d?["dados"] is not JsonNode dados) return null;
            lock (guardados) guardados.TryAdd(ch, dados.DeepClone());
            return dados;
        }
        catch (Exception e) { Registro.Escreve("guardado: " + e.Message); return null; }
    }

    /// <summary>Guarda uma resposta como se tivesse vindo do motor (a Conferência junta as áreas conferidas na lista do Otimizar).</summary>
    public static void Guarda(string metodo, object? p, JsonNode? r)
    {
        if (Exemplo) return;
        string ch = Chave(metodo, p);
        lock (guardados) guardados[ch] = r?.DeepClone();
        // a conferência de uma área só fica na memória: quem guarda a lista inteira é o Otimizar, já com as áreas juntas
        if (r == null || !vaoParaODisco.Contains(metodo) || ch.Contains("\"conferir\":true")) return;
        var copia = new JsonObject { ["versao"] = Versao, ["dados"] = r.DeepClone() }.ToJsonString();
        // gravado fora da linha da tela, num arquivo temporário trocado de uma vez (quem lê nunca vê meio arquivo)
        _ = Task.Run(() =>
        {
            try
            {
                Directory.CreateDirectory(PastaCache);
                var arq = ArqDe(ch); var tmp = arq + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                File.WriteAllText(tmp, copia);
                File.Move(tmp, arq, true);
            }
            catch (Exception e) { Registro.Escreve("guardar: " + e.Message); }
        });
    }

    static string Versao => typeof(Servico).Assembly.GetName().Version?.ToString() ?? "";

    /// <summary>Muda o PC: abre o motor elevado na primeira vez (o Windows pergunta se pode).</summary>
    public static async Task<JsonNode?> Muda(string metodo, object? p = null, Action<string, JsonNode?>? evento = null)
    {
        if (Exemplo) return Simulador != null ? await Simulador(metodo, p, evento) : DadosDeExemplo.Para(metodo);
        await abrindoElevado.WaitAsync();
        MotorElevado m;
        try { if (elevado == null) { var e = await MotorElevado.Abre(); e.Caiu += _ => { if (elevado == e) elevado = null; }; elevado = e; } m = elevado; }
        finally { abrindoElevado.Release(); }
        Interlocked.Increment(ref Atualizacao.EmUso);   // nada de trocar de versão no meio de uma mudança (contador: podem ser duas)
        try { return await m.Pede(metodo, p, evento); }
        finally { Interlocked.Decrement(ref Atualizacao.EmUso); }
    }

    public static async Task Fecha()
    {
        if (comum != null) await comum.DisposeAsync();
        if (elevado != null) await elevado.DisposeAsync();
    }

    /// <summary>A leitura de agora do segundo plano, direto do arquivo (sem motor: atualiza a cada segundo sem custo).</summary>
    public static JsonNode? Agora()
    {
        if (Exemplo) return AgoraSimulado?.Invoke() ?? DadosDeExemplo.Para("agora");
        try
        {
            var arq = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".katharos", "agora.json");
            if (!File.Exists(arq)) return null;
            double idade = (DateTime.Now - File.GetLastWriteTime(arq)).TotalSeconds;
            if (idade > 600) return null;
            JsonNode? a;
            using (var f = new FileStream(arq, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) a = JsonNode.Parse(f);
            // num PC lento o segundo plano espaça as leituras (até 30 s): o limite acompanha o ritmo que ele mesmo informa; senão a
            // janela dizia "desligado" com o acompanhamento rodando, e "ligar" parecia não fazer nada
            double limite = Math.Max(20, 3 * (a.D("espera_s") ?? 0) + 5);
            return idade > limite ? null : a;
        }
        catch { return null; }
    }
}

/// <summary>Os dados de exemplo das fotos: os mesmos números do site, no formato exato da API (tests/api/contrato.json).</summary>
public static class DadosDeExemplo
{
    static JsonNode? itens;

    public static JsonNode? Para(string metodo) => metodo switch
    {
        "inicio" => JsonNode.Parse("""
            {"raiox": {"quando": "2026-11-10T09:12:00", "nota": 72, "total": 3, "achados": [
               {"titulo": "Driver da placa de vídeo de março", "impacto": 3, "evidencia": "NVIDIA 551.86. O novo corrige travadas em jogos DirectX 12.", "faz": "Baixe pelo app da NVIDIA ou pelo site.", "comando": "atualizar"},
               {"titulo": "Muitos programas abrindo com o Windows", "impacto": 1, "evidencia": "7 programas que dá para desligar abrem sozinhos (atrasam uns 14 s no boot): Microsoft Teams, Spotify, Steam, Discord, Epic Games Launcher…", "faz": "", "comando": "inicializacao", "categoria": "inicialização"},
               {"titulo": "Memória em canal único", "impacto": 1, "evidencia": "Um pente de 16 GB. Dois de 8 GB rendem até 15 % mais em jogos.", "faz": "", "comando": ""}]},
             "pc": {"disco_livre_gb": 182, "disco_total_gb": 476},
             "temperatura": {"cpu": 47, "cpu_fonte": "MSI Afterburner", "gpu": 44, "gpu_fonte": "driver de vídeo"},
             "ultima_mudanca": {"pacote": "privacidade", "titulo": "privacidade", "quando": "2026-11-08T21:40", "itens": 96},
             "segundo_plano": {"rodando": true, "ligado": true, "cpu_pct": 0.1, "ram_mb": 52, "intervalo_s": 1},
             "aviso_aceito": true, "primeira_vez": false,
             "motor": {"frase": "O que segura os seus jogos: a CPU freando.", "quando": "2026-11-10T09:30:00",
                       "acao": {"id": "causa-economia", "titulo": "Plano de energia de desempenho na tomada", "comando": "energia", "area": "energia",
                                "porque": "Em 14 sessões de jogo (21,5 h), a CPU rodou abaixo de 75 % da velocidade em 31 % do tempo, sem calor.",
                                "previsao": "plano de energia de desempenho na tomada.", "desfazer": "katharos desfazer energia", "confianca": "alta"}}}
            """),
        "itens" => itens ??= Carrega("exemplo-itens.json"),
        "agora" => JsonNode.Parse("""
            {"cpu": 38, "nucleo_max": 71, "gpu": 97, "vram_gb": 7.9, "vram_total_gb": 8, "ram_pct": 61, "ram_gb": 9.8, "ram_total_gb": 16,
             "disco": 6, "disco_le_mbs": 2.1, "temp_cpu": 72, "temp_cpu_fonte": "MSI Afterburner", "temp_gpu": 71, "temp_gpu_fonte": "driver de vídeo",
             "intervalo_s": 1, "segundo_plano": {"cpu_pct": 0.1, "ram_mb": 52},
             "jogo": {"nome": "eldenring", "min": 47, "principal": "gpu", "fps": 118, "fps_med": 118, "fps_1low": 74, "travadas_por_min": 2},
             "conclusoes": [{"id": "vram", "nivel": 1, "titulo": "Memória da placa de vídeo quase cheia", "texto": "7,9 de 8 GB. Baixe a qualidade das texturas no jogo: acima disso ele engasga."},
                            {"id": "gpu", "nivel": 0, "titulo": "A placa de vídeo é o limite", "texto": "Isso é o esperado num jogo pesado. Mais FPS vem de baixar resolução ou qualidade, não de otimizar o Windows."}]}
            """),
        "aviso" => Carrega("exemplo-aviso.json"),
        "historico" => Historico(),
        "config_ler" => Carrega("exemplo-config.json"),
        "raiox_guardado" => JsonNode.Parse("""
            {"quando": "2026-11-10T09:12:00", "nota": 74, "nota_raiox": 72,
             "pesa": [{"titulo": "Driver da placa de vídeo de março", "pontos": 14}, {"titulo": "11 programas abrem junto com o Windows", "pontos": 6}],
             "pc": {"modelo": "ASUS TUF Gaming A15", "windows": "Windows 11 25H2 Pro", "cpu": "AMD Ryzen 7 7735HS · 8 núcleos", "ram": "16 GB DDR5 · 1 pente", "disco": "NVMe 512 GB · 182 GB livres", "video": "NVIDIA GeForce RTX 4060 Laptop"},
             "achados": [
               {"titulo": "Driver da placa de vídeo de março", "impacto": 3, "evidencia": "NVIDIA 551.86, de março. O novo corrige travadas em jogos DirectX 12.", "faz": "Baixe pelo app da NVIDIA ou em nvidia.com/drivers.", "comando": "atualizar", "categoria": "saúde"},
               {"titulo": "Muitos programas abrindo com o Windows", "impacto": 1, "evidencia": "7 programas que dá para desligar abrem sozinhos (atrasam uns 14 s no boot): Microsoft Teams, Spotify, Steam, Discord, Epic Games Launcher…", "faz": "Tire o que você não usa logo ao ligar.", "comando": "inicializacao", "categoria": "inicialização"},
               {"titulo": "Memória em canal único", "impacto": 1, "evidencia": "Um pente de 16 GB. Dois de 8 GB rendem até 15 % mais em jogos.", "faz": "Ao comprar memória, prefira dois pentes iguais.", "comando": "", "categoria": "memória"},
               {"titulo": "Telemetria, anúncios e IA do Windows", "impacto": 0, "evidencia": "Ligados por padrão em toda instalação.", "faz": "Desligar por políticas oficiais (reversível).", "comando": "privacidade", "categoria": "segurança"},
               {"titulo": "Arquivos temporários ocupando 14 GB", "impacto": 1, "evidencia": "Cache de atualização e temporários.", "faz": "", "comando": "limpar", "categoria": "disco", "resolvido": "aplicado em 10/11 21:40, depois deste raio-x"}],
             "motor": {"ainda_nao_sei": false, "achados": [{"titulo": "CPU freando nos jogos", "vi": "em 14 sessões de jogo (21,5 h), CPU freando em 31 % do tempo", "confianca": "alta", "fonte": "sessões do segundo plano", "tipo": "limite"}]}}
            """),

        "sugestoes" => JsonNode.Parse("""
            {"diagnosticos": [{"problema": "jogos", "titulo": "O que segura os seus jogos", "causa": "economia", "nome": "economia de energia", "confianca": "alta",
                               "evidencias": ["em 14 sessões de jogo (21,5 h), CPU freando em 31 % do tempo", "parte das leituras recentes foi na bateria"],
                               "descartadas": [{"causa": "calor", "motivo": "descartada: a temperatura ficou abaixo do limite em todas as sessões"}],
                               "faria": "plano de energia de desempenho na tomada (no notebook, ligar a troca automática)",
                               "mudaria": "se aparecer calor acima do seguro, a causa passa a ser calor"}],
             "propostas": [{"id": "causa-economia", "titulo": "Plano de energia de desempenho na tomada", "porque": "x", "comando": "energia", "confianca": "alta", "tipo": "acao",
                            "explicacao": {"vi": "Em 14 sessões de jogo (21,5 h), a CPU rodou abaixo de 75 % da velocidade em 31 % do tempo.", "faria": "plano de desempenho na tomada; na bateria continua economizando."},
                            "previsao": {"texto": "a CPU deixa de frear com carga"}, "risco": "mais consumo de energia na tomada", "desfazer": "katharos desfazer energia"},
                           {"id": "inicializacao-lenta", "titulo": "Tirar 3 programas da inicialização", "porque": "Nos últimos 14 dias o PC levou 41 s em média para ficar pronto; Teams, OneDrive e Steam somam 14 s.", "comando": "inicializacao", "confianca": "média", "tipo": "acao",
                            "previsao": {"texto": "boot uns 14 s mais rápido"}, "risco": "baixo: o programa continua instalado", "desfazer": "katharos desfazer inicializacao"},
                           {"id": "saude:kp41", "titulo": "O PC desligou sem avisar", "porque": "3 ocorrências em 30 dias (última vez em 09/11 22:14). Confira temperatura, a fonte e o cabo de energia.", "comando": "medir", "confianca": "alta", "tipo": "leitura",
                            "certeza": "aconteceu", "causa": "a investigar", "evidencia": "3 ocorrências em 30 dias (última vez em 09/11 22:14)", "faz": "Confira temperatura, a fonte e o cabo de energia. Se for notebook, veja o carregador e a bateria.",
                            "explica": "O Windows foi desligado sem passar pelo desligamento normal: queda de energia, fonte, superaquecimento ou travamento seguido de reset no botão."}],
             "linha_do_tempo": [{"id": "jogos", "titulo": "Itens de jogo", "quando": "2026-11-02T20:10", "previsto": "1% mais lento melhor", "veredito": "como previsto", "cor": "verde", "antes": 61, "depois": 74, "un": "FPS", "respondido": "sim"},
                                {"id": "servicos", "titulo": "Serviços que este PC não usa", "quando": "2026-10-28T19:00", "previsto": "menos RAM em uso", "veredito": "sem diferença", "cor": "cinza", "antes": 6.6, "depois": 6.5, "un": "GB"}]}
            """),
        "sessoes" => Sessoes(),
        "envio_secoes" => JsonNode.Parse("""
            {"secoes": [{"id": "sistema", "titulo": "O PC e o Windows", "explica": "modelo, processador, placa de vídeo, memória, disco, versão e idioma do Windows"},
                        {"id": "erros", "titulo": "Erros do Katharos", "explica": "erros e avisos do motor, da janela e do acompanhamento nos últimos 30 dias"},
                        {"id": "historico", "titulo": "O que foi aplicado", "explica": "cada pacote aplicado ou desfeito, com quando e quais itens"},
                        {"id": "eficiencia", "titulo": "O que cada otimização rendeu", "explica": "o que cada item mudou medido antes e depois, e as suas respostas"},
                        {"id": "saude", "titulo": "Saúde do PC", "explica": "nota e achados do raio-x, drivers que travam e o quanto o Katharos pesa"},
                        {"id": "jogos", "titulo": "Jogos", "explica": "sessões de jogo com FPS médio, 1% mais lento e o que limitou"}],
             "feedback_tipos": ["problema", "ideia", "elogio", "outro"],
             "envios": [{"codigo": "KTH-3MZ8QA", "tipo": "ambos", "quando": "2026-11-09T20:14:00", "versao": "4.0.2"}]}
            """),
        "envio_montar" => JsonNode.Parse("""
            {"pacote": {"esquema": 1, "tipo": "ambos", "katharos": "4.2.0", "enviado": "2026-11-11T15:30:00", "id_pc": "0123456789abcdef",
                        "feedback": {"tipo": "problema", "texto": "O acompanhamento demora para ligar.", "nota": 4, "contato": null}},
             "resumo": [{"titulo": "Feedback", "texto": "problema, 35 letras, nota 4 de 5"}, {"titulo": "Erros do Katharos", "texto": "2 avisos ou erros ao aplicar, 6 linhas de erro dos registros"},
                        {"titulo": "O que cada otimização rendeu", "texto": "41 itens medidos, 3 rodadas antes e depois, 2 respostas suas"}],
             "bytes": 48213, "json": "{\n \"esquema\": 1,\n \"tipo\": \"ambos\"\n}"}
            """),
        "novidades" => JsonNode.Parse("""
            {"versao": "4.0.2", "mostrar": true, "versoes": [{"versao": "4.0.2", "data": "11 de novembro de 2026",
              "resumo": "Correção da interface: a janela carregava os dados para sempre e o botão de ligar o acompanhamento só fazia a tela piscar.",
              "itens": [{"titulo": "Ligar o acompanhamento", "texto": "a tela Ao vivo não se refaz mais a cada segundo, e o clique no botão pega."},
                        {"titulo": "Carregando para sempre", "texto": "o motor avisa que está pronto antes do preparo, e a janela desiste de um motor mudo com \"tentar de novo\"."}]}]}
            """),
        "linha_de_base" => JsonNode.Parse("""{"metricas": {"cpu": {"jogo": {"p10": 22, "p90": 58, "dias": 12}}, "ram": {"jogo": {"p10": 52, "p90": 66, "dias": 12}}, "temp_cpu": {"jogo": {"p10": 61, "p90": 78, "dias": 12}}, "disco": {"jogo": {"p10": 1, "p90": 12, "dias": 12}}}}"""),
        "memoria_programas" => MemoriaProgramas(),
        "fps_estado" => JsonNode.Parse("""{"liberado": true}"""),
        "manutencao_estado" => JsonNode.Parse("""{"ligada": true, "freq": "semanal", "ultima": "2026-11-09T03:12:00"}"""),
        "memoria" => JsonNode.Parse("""{"contagens": {"minutos": 41230, "horas": 0, "sessoes": 14, "resultados": 3}, "desde": "2026-09-30T18:02:00", "bytes": 9400000}"""),
        "perguntar" => JsonNode.Parse("""
            {"resposta": "O que segura os seus jogos: economia de energia. O que eu vi: CPU freando em 31 % do tempo nas sessões de jogo. Plano de energia de desempenho na tomada.",
             "comandos": [{"tipo": "comando", "area": "energia", "id": "energia", "titulo": "plano de energia"}, {"tipo": "comando", "area": "travadas", "id": "travadas", "titulo": "qual driver trava o PC"}]}
            """),
        "aplicado" => JsonNode.Parse("""
            {"ponto": "2026-11-08T21:38:00", "pacotes": [
              {"pacote": "inicializacao", "titulo": "inicialização", "quando": "2026-11-09T20:02", "itens": ["ini:Adobe Creative Cloud", "ini:Cortana"], "por_item": ["ini:Adobe Creative Cloud", "ini:Cortana"], "so_pacote": 0,
               "titulos": {"ini:Adobe Creative Cloud": "Adobe Creative Cloud", "ini:Cortana": "Cortana"}, "desfaz": true},
              {"pacote": "servicos", "titulo": "serviços", "quando": "2026-11-08T21:50", "itens": ["xbox-save", "fax", "mapas", "telefonia"], "por_item": ["xbox-save", "fax", "mapas", "telefonia"], "so_pacote": 0,
               "titulos": {"xbox-save": "Salvamento de jogos do Xbox", "fax": "Fax", "mapas": "Gerenciador de mapas baixados", "telefonia": "Telefonia"}, "desfaz": true},
              {"pacote": "privacidade", "titulo": "privacidade", "quando": "2026-11-08T21:40", "itens": ["a","b","c","d","e","f","g","h","i","j","k","l","m","n","o","p","q","r"], "por_item": [], "so_pacote": 18, "desfaz": true},
              {"pacote": "jogos", "titulo": "jogos", "quando": "2026-11-02T20:10", "itens": ["a","b","c","d","e","f","g"], "desfaz": true},
              {"pacote": "apps", "titulo": "apps da Loja", "quando": "2026-11-02T20:05", "itens": ["a","b","c","d"], "desfaz": false}]}
            """),
        _ => null,
    };

    static JsonNode MemoriaProgramas()
    {
        var r = new Random(3);
        JsonArray Horas(double base_) => new(Enumerable.Range(0, 24).Select(h => (JsonNode?)(h is >= 2 and <= 7 ? null : JsonValue.Create(Math.Round(base_ * (0.7 + r.NextDouble() * 0.5))))).ToArray());
        JsonObject P(string proc, string nome, string classe, string oque, string faz, double agora, double media, double pico, params string[] acoes) => new()
        {
            ["processo"] = proc, ["nome"] = nome, ["classe"] = classe, ["o_que_e"] = oque, ["faz"] = faz, ["acoes"] = new JsonArray(acoes.Select(a => (JsonNode)JsonValue.Create(a)!).ToArray()),
            ["agora_mb"] = agora, ["media_24h_mb"] = media, ["pico_24h_mb"] = pico, ["media_7d_mb"] = media * 0.95, ["pico_7d_mb"] = pico * 1.1, ["horas"] = Horas(media), ["leituras"] = 8400,
        };
        return new JsonObject
        {
            ["programas"] = new JsonArray(
                P("chrome", "Google Chrome", "conhecido", "o navegador do Google, com as abas e extensões", "feche abas e veja as extensões", 3120, 2650, 4410, "fechar", "desinstalar"),
                P("Teams", "Microsoft Teams", "conhecido", "chat e reuniões da Microsoft", "tire da inicialização se não usa todo dia", 980, 910, 1240, "inicializacao", "fechar", "desinstalar"),
                P("svchost", "svchost", "protegido", "serviços do Windows agrupados", "faz parte do Windows ou da proteção: o Katharos nunca mexe", 1410, 1380, 1520),
                P("Discord", "Discord", "conhecido", "chat de voz", "tire da inicialização se não usa todo dia", 640, 590, 820, "inicializacao", "fechar", "desinstalar"),
                P("MsMpEng", "MsMpEng", "protegido", "o antivírus do Windows (Defender) verificando arquivos", "faz parte do Windows ou da proteção: o Katharos nunca mexe", 310, 280, 650),
                P("xyzhelper", "xyzhelper", "desconhecido", "não conheço este programa", "", 220, 210, 240),
                P("cs2", "cs2", "desconhecido", "não conheço este programa", "", 0, 2800, 4000).Com(o => o["agora_mb"] = null),
                P("Spotify", "Spotify", "conhecido", "música", "tire da inicialização se não usa todo dia", 0, 420, 610, "inicializacao", "fechar").Com(o => o["agora_mb"] = null)),
            ["pressao"] = new JsonObject { ["nivel"] = "apertada", ["texto"] = "Apertada: ainda dá conta, mas abrir mais um programa pesado já começa a engasgar.", ["commit_pct"] = 84.0, ["comprimida_gb"] = 1.2, ["comprimida_pct"] = 7.5 },
            ["desde"] = DateTime.Today.AddDays(-6).ToString("yyyy-MM-dd") + "T08:00", ["ram_total_gb"] = 16, ["dias"] = 6.4,
        };
    }

    static JsonNode Sessoes()
    {
        var d = JsonNode.Parse("""
            {"resumo": {"sessoes": 14, "horas": 21.5, "principal": "gpu", "temp_cpu_max": 84},
             "comparacoes": [{"jogo": "eldenring", "rotulo": "1% mais lento", "antes": 61, "depois": 74, "veredito": "melhor", "nome_pacote": "jogos", "quando": "2026-11-02T20:10"},
                             {"jogo": "eldenring", "rotulo": "FPS médio", "antes": 116, "depois": 118, "veredito": "sem diferença", "nome_pacote": "jogos", "quando": "2026-11-02T20:10"}],
             "sessoes": [{"jogo": "cs2", "inicio": "2026-11-08T22:05:00", "min": 64, "principal": "cpu", "fps_med": 287, "fps_1low": 142, "temp_cpu_max": 81},
                         {"jogo": "eldenring", "inicio": "2026-11-09T20:31:00", "min": 112, "principal": "gpu", "fps_med": 117, "fps_1low": 73, "temp_cpu_max": 76},
                         {"jogo": "eldenring", "inicio": "2026-11-10T19:02:00", "min": 47, "principal": "gpu", "fps_med": 118, "fps_1low": 74, "temp_cpu_max": 77}]}
            """)!;
        var ev = new JsonArray();
        double[] low = { 61, 63, 60, 64, 72, 74, 73, 75 };
        for (int i = 0; i < low.Length; i++) ev.Add(new JsonObject { ["inicio"] = DateTime.Today.AddDays(i - 12).ToString("yyyy-MM-dd") + "T20:00:00", ["fps_med"] = 116 + i % 3, ["fps_1low"] = low[i], ["travadas_por_min"] = i < 4 ? 2.1 : 0.6 });
        d["por_jogo"] = new JsonArray(
            new JsonObject { ["jogo"] = "eldenring", ["sessoes"] = 8, ["horas"] = 14.2, ["segura"] = new JsonArray(new JsonObject { ["nome"] = "placa de vídeo no limite", ["pct"] = 64 }, new JsonObject { ["nome"] = "CPU abaixo da velocidade", ["pct"] = 18 }),
                             ["evolucao"] = ev, ["recomendacao"] = new JsonObject { ["titulo"] = "O que segura os seus jogos", ["nome"] = "economia de energia", ["faria"] = "plano de energia de desempenho na tomada" } },
            new JsonObject { ["jogo"] = "cs2", ["sessoes"] = 6, ["horas"] = 7.3, ["segura"] = new JsonArray(new JsonObject { ["nome"] = "CPU segurando o jogo", ["pct"] = 41 }), ["evolucao"] = new JsonArray() });
        return d;
    }

    // 45 dias de medidas de exemplo: o boot cai no dia em que "inicialização" foi aplicada (dia 28)
    static JsonNode Historico()
    {
        var r = new Random(5); var hoje = DateTime.Today; var series = new JsonArray();
        (string chave, string rot, string un, int casas, Func<int, double> f)[] ms = {
            ("boot_s", "o tempo de boot", "s", 0, i => i < 28 ? 46 + r.NextDouble() * 6 : 24 + r.NextDouble() * 3),
            ("ram_usada", "a RAM em uso", "GB", 1, i => 6.4 + r.NextDouble() * .6 - (i >= 28 ? .5 : 0)),
            ("livre_c", "o espaço livre em C:", "GB", 0, i => 196 - i * .4 + (i >= 28 ? 9 : 0)),
            ("processos", "o número de processos", "", 0, i => 214 - (i >= 28 ? 31 : 0) + r.Next(0, 9)) };
        foreach (var m in ms)
        {
            var pts = new JsonArray();
            for (int i = 0; i < 45; i++) pts.Add(new JsonObject { ["dia"] = hoje.AddDays(i - 44).ToString("yyyy-MM-dd"), ["v"] = Math.Round(m.f(i), m.casas) });
            var vs = pts.Take(28).Select(x => (double)x!["v"]!).OrderBy(x => x).ToList();
            series.Add(new JsonObject { ["chave"] = m.chave, ["rotulo"] = m.rot, ["unidade"] = m.un, ["casas"] = m.casas, ["pontos"] = pts,
                                        ["faixa"] = new JsonObject { ["p10"] = vs[(int)(vs.Count * .1)], ["p90"] = vs[(int)(vs.Count * .9)] } });
        }
        string q = hoje.AddDays(28 - 44).ToString("yyyy-MM-dd") + "T21:40";
        return new JsonObject
        {
            ["anomalias"] = new JsonArray(new JsonObject { ["dia"] = hoje.AddDays(-3).ToString("yyyy-MM-dd"), ["titulo"] = "A RAM dos serviços do Windows está acima do normal deste PC", ["tipo"] = "anomalia", ["confianca"] = "média", ["dias"] = 2,
                ["vi"] = "nas últimas 24 horas, sem jogo aberto, a RAM dos serviços do Windows ficou em 3,1 GB (mediana de 820 minutos). O normal deste PC nos 14 dias antes era 2,4 GB (entre 2,2 e 2,6)" }),
            ["series"] = series, ["marcas"] = new JsonArray(new JsonObject { ["quando"] = q, ["titulo"] = "inicialização" }), ["tendencia"] = new JsonArray(),
            ["efeitos"] = new JsonArray(new JsonObject { ["titulo"] = "inicialização", ["quando"] = q, ["medidas"] = new JsonArray(
                new JsonObject { ["rotulo"] = "o tempo de boot", ["veredito"] = "melhorou", ["antes"] = 49, ["depois"] = 25, ["casas"] = 0, ["unidade"] = "s" },
                new JsonObject { ["rotulo"] = "o número de processos", ["veredito"] = "melhorou", ["antes"] = 218, ["depois"] = 187, ["casas"] = 0, ["unidade"] = "" },
                new JsonObject { ["rotulo"] = "a RAM em uso", ["veredito"] = "sem diferença mensurável", ["antes"] = 6.7, ["depois"] = 6.3, ["casas"] = 1, ["unidade"] = "GB" }) }),
        };
    }

    static JsonNode? Carrega(string nome)
    {
        using var s = AssetLoader.Open(new Uri("avares://Katharos/Assets/" + nome));
        return JsonNode.Parse(s);
    }
}
