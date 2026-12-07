using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Layout;
using static Katharos.App.Ui;

namespace Katharos.App.Telas;

/// <summary>Início: como o PC está e o próximo passo. Abre na hora, só com o que já está guardado (nada roda).</summary>
public class Inicio : Tela
{
    // uma área conferida por trás pode resolver um achado: o Início relê (só redesenha se mudou)
    public Inicio()
    {
        void Conferida(string _, JsonNode __) { if (!relendo) { relendo = true; Avalonia.Threading.DispatcherTimer.RunOnce(async () => { relendo = false; await Recarrega(); }, TimeSpan.FromMilliseconds(400)); } }
        AttachedToVisualTree += (_, _) => Conferencia.AreaPronta += Conferida;
        DetachedFromVisualTree += (_, _) => Conferencia.AreaPronta -= Conferida;
    }
    bool relendo;

    protected override async Task Carrega()
    {
        var cab = Cabecalho("Início", null);
        // a última leitura aparece na hora; a nova troca quando chegar (só se mudou)
        var g = Servico.Guardado("inicio");
        jogos = Servico.Guardado("sessoes", new { dias = 30 });
        if (g != null) Desenha(cab, g); else Monta(cab, Carregando("Lendo o que já está guardado").secao);
        var d = await Servico.Le("inicio");
        try { jogos = await Servico.Le("sessoes", new { dias = 30 }); } catch (Exception e) { Registro.Escreve("início: sessões: " + e.Message); }
        try { tarefas = await Servico.Le("tarefas", new { consertar = true }); } catch (Exception e) { Registro.Escreve("início: tarefas: " + e.Message); }
        try { intel = await Servico.Le("sugestoes"); } catch (Exception e) { Registro.Escreve("início: propostas: " + e.Message); }
        if (g == null || g.ToJsonString() != d?.ToJsonString()) Desenha(cab, d);
        else if (jogosDesenhados != jogos?.ToJsonString() || tarefasDesenhadas != tarefas?.ToJsonString() || intelDesenhada != intel?.ToJsonString()) Desenha(cab, d);
    }

    /// <summary>O número herói em matriz de pontos (UI 2, a assinatura visual): só a nota do PC usa.</summary>
    static Control NumeroMatriz(string rotulo, string valor, string unidade, string contexto, Avalonia.Media.IBrush corContexto)
    {
        var num = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = {
            new Katharos.App.Controles.Matriz { Texto = valor, Passo = 6.5, Cor = Tema.Osso, VerticalAlignment = VerticalAlignment.Bottom },
            T(unidade, "unidade").Com(t => t.VerticalAlignment = VerticalAlignment.Bottom) } };
        return new Border { Padding = new Avalonia.Thickness(32, 24), Child = new StackPanel { Spacing = 8, Children = { Rotulo(rotulo), num, T(contexto, null, corContexto, 13, true) } } };
    }

    /// <summary>O número com um anel fino ao lado (a nota enche o anel: dá para ler de longe).</summary>
    static Control ComAnel(Control numero, double valor, Avalonia.Media.IBrush cor)
    {
        // no canto de cima, por cima da célula: o número continua com a largura inteira (ao lado, ele quebrava em três linhas)
        return new Avalonia.Controls.Grid { Children = { numero, new Katharos.App.Controles.Anel { Valor = valor, Cor = cor, Width = 40, Height = 40, Espessura = 4,
            Margin = new Avalonia.Thickness(0, 22, 22, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top } } };
    }

    JsonNode? tarefas;
    // as propostas do motor ("o que eu faria"): até a 4.5 numa tela Central à parte; na 5.0.0, aqui (pedido do dono)
    JsonNode? intel;
    string? intelDesenhada;
    string? tarefasDesenhadas;

    /// <summary>A manutenção agendada que parou (Python apagado, katharos.py sumido): diz desde quando e conserta com um clique.</summary>
    Control? AvisoTarefas()
    {
        tarefasDesenhadas = tarefas?.ToJsonString();
        var quebrada = tarefas.A("tarefas").FirstOrDefault(t => t.S("problema") != "");
        if (quebrada == null) return null;
        string ult = tarefas?.S("manut_ultima") is string u && u != "" ? $"A última foi {Quando(u)}." : "Ela ainda não rodou.";
        return G(new StackPanel { Children = { Linha("A manutenção agendada parou",
            $"{Maiuscula(quebrada.S("problema"))}. {ult} Sem ela, o histórico não anda e o que o Windows desfaz não volta sozinho.",
            Etiqueta("parada", Tema.Vermelho), Botao("Consertar", true, async () => await ConsertaTarefas()), "desfazer") } });
    }

    async Task ConsertaTarefas()
    {
        var j = Janela.Atual!;
        j.MostraCaixa(Janela.Caixa("Consertando", Andamento("Esperando a permissão de administrador do Windows").painel));
        Trabalho.Comeca("Consertando a manutenção…");
        try
        {
            var r = await Servico.Muda("tarefas_consertar");
            bool ok = r.A("tarefas").All(t => t.S("problema") == "");
            tarefas = r;
            j.MostraCaixa(Janela.Caixa(ok ? "Consertada" : "Não deu", T(ok ? "A manutenção volta a rodar no horário de sempre." : "O detalhe está no relatório do Katharos.", "sub"),
                Botao("Fechar", true, () => { j.FechaCaixa(); _ = Recarrega(); })), true);
        }
        catch (Exception e) { MostraErro(e, "Não deu para consertar"); }
        finally { Trabalho.Termina(); }
    }

    JsonNode? jogos;
    string? jogosDesenhados;

    void Desenha(Control cab, JsonNode? d)
    {
        var rx = d?["raiox"];

        // a ação principal: uma só, a que faz mais sentido agora
        Control passo;
        if (rx == null)
            passo = Proximo("Faça o raio-x", "1 a 3 minutos. Só lê.",
                            Botao("Fazer o raio-x", true, () => Abre("raiox")));
        else
        {
            var achados = rx.A("achados").ToList();
            int graves = achados.Count(a => a.D("impacto") >= 3);
            passo = achados.Count == 0
                ? Proximo("Nada urgente", "O último raio-x não achou problema.",
                          Botao("Otimizar", true, () => Abre("otimizar")))
                : Proximo(achados.Count == 1 ? "Resolver 1 coisa que o raio-x achou" : $"Resolver {achados.Count} coisas que o raio-x achou",
                          (graves > 0 ? $"{(graves == 1 ? "Uma é grave" : graves + " são graves")}: {achados[0].S("titulo")}." : "Nenhuma é grave.")
                          + (rx.D("resolvidos") is double rs && rs > 0 ? $" {(rs == 1 ? "Uma já foi resolvida" : Num(rs) + " já foram resolvidas")} desde o raio-x." : ""),
                          Botao("Ver o diagnóstico", true, () => Abre("raiox")));
            // raio-x velho (relatório KTH-9F7K54: três semanas, feito pela 4.4.0): a nota e os achados são de outro PC e de outras regras
            if (!Servico.Exemplo && DateTime.TryParse(rx.S("quando"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var feito) && (DateTime.Now - feito).TotalDays >= 14)
                passo = Proximo("Refaça o raio-x", $"O último é de {(int)(DateTime.Now - feito).TotalDays} dias atrás: o PC mudou desde então, e as regras da nota também. 1 a 3 minutos. Só lê.",
                                Botao("Fazer o raio-x de novo", true, () => Abre("raiox")));
            // fez o raio-x e parou (relatório KTH-9F7K54: da 4.4.0 à 5.0.2 sem aplicar nada): passado um dia, e sem nada aplicado em 7 dias,
            // o passo vira a correção do achado mais pesado que o Katharos resolve. A caixa mostra o que muda e como desfazer antes de confirmar.
            else if (!Servico.Exemplo && DateTime.TryParse(rx.S("quando"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var rxQuando)
                     && (DateTime.Now - rxQuando).TotalDays >= 1 && NadaAplicado(d?["ultima_mudanca"], 7))
            {
                var resolve = achados.Where(a => Rotas.EhArea(a.S("comando")) && a.S("tipo") is not ("leitura" or "info") && !a.B("so_orienta") && a.S("resolvido") == "").ToList();
                if (resolve.Count > 0)
                    passo = Proximo(resolve.Count == 1 ? "1 problema do raio-x tem conserto aqui" : $"{resolve.Count} problemas do raio-x têm conserto aqui",
                                    $"Comece por: {resolve[0].S("titulo")}.",
                                    "Antes de confirmar, aparece o que vai mudar. Tudo volta pelo Desfazer.",
                                    Detalhe.Botoes(resolve[0], Abre, "Início", primario: true));
            }
        }

        // I16: quando o motor já concluiu algo, a frase principal e a ação que mais rende vêm dele (com a previsão e como desfazer)
        var motor = d?["motor"];
        var acao = motor?["acao"];
        if (acao != null && motor.S("frase") != "")
        {
            string cmd = acao.S("comando");
            // à vista só o que eu faria (uma frase); o porquê e como voltar ficam em "detalhes"
            var det = new List<string> { Primeira(acao.S("porque")) };
            if (acao.S("desfazer") != "") det.Add("Para voltar: " + ComoDesfazer(acao.S("desfazer")) + ".");
            passo = Proximo(motor.S("frase"), acao.S("previsao") != "" ? Primeira(acao.S("previsao")).TrimEnd('.') + "." : "", string.Join(" ", det), Detalhe.Botoes(acao, Abre, "Central", primario: true));
        }
        // 2.13: primeira abertura guiada, em três passos (o raio-x só lê; mudar vem depois e sempre item por item)
        if (d.B("primeira_vez")) passo = PrimeirosPassos(d?["pc"].B("notebook") == true);

        double? nota = rx.D("nota"), notaRx = rx.D("nota_raiox");
        var t = d?["temperatura"];
        double? tc = t.D("cpu");
        var pc = d?["pc"];
        double? livre = pc.D("disco_livre_gb"), total = pc.D("disco_total_gb");
        var numeros = S(Celulas(
            ComAnel(NumeroMatriz("Nota do PC", nota.HasValue ? Num(nota) : "-", "de 100",
                   nota == null ? "faça o raio-x para ter a nota" : (nota >= 80 ? "bem cuidado" : nota >= 55 ? "dá para melhorar" : "precisa de atenção")
                       + (notaRx is double nr && nr != nota ? $" · era {Num(nr)} no raio-x" : " · raio-x " + Quando(rx.S("quando"))),
                   nota == null ? Tema.Apagado : nota >= 80 ? Tema.Verde : nota >= 55 ? Tema.Ambar : Tema.Vermelho),
                   nota ?? 0, nota == null ? Tema.Apagado : nota >= 80 ? Tema.Verde : nota >= 55 ? Tema.Ambar : Tema.Vermelho),
            Numero("Temperatura da CPU", tc.HasValue ? Num(tc) : "-", "°C",
                   tc == null ? "sem leitura: abra o MSI Afterburner ou o HWiNFO" : (tc >= 90 ? "quente" : tc >= 80 ? "morna" : "normal") + " · lida do " + t.S("cpu_fonte"),
                   tc == null ? Tema.Apagado : tc >= 90 ? Tema.Vermelho : tc >= 80 ? Tema.Ambar : Tema.Verde),
            Numero("Espaço livre no C:", livre.HasValue ? Num(livre) : "-", total.HasValue ? "GB de " + Num(total) : "GB",
                   livre == null ? "aparece depois do raio-x" : livre < 15 ? "quase cheio" : livre < 40 ? "apertado" : "folgado",
                   livre == null ? Tema.Apagado : livre < 15 ? Tema.Vermelho : livre < 40 ? Tema.Ambar : Tema.Verde)));

        // as três coisas que mais importam agora (o motor já tirou as resolvidas depois do raio-x); o diagnóstico completo fica no Raio-x
        Control? lista = null;
        if (rx != null && rx.A("achados").Any())
        {
            var p = new StackPanel { Children = { Subtitulo("O mais importante agora", null, "alerta") } };
            foreach (var a in rx.A("achados").Take(3))
            {
                var (g, cor) = Gravidade((int)(a.D("impacto") ?? 0));
                // a barra fina à esquerda diz a gravidade de longe (vermelho só para o grave: "vermelho é quebrado, não 'olhe aqui'")
                // só o grave e a atenção ganham a barra (na dica, cinza, ela parecia uma linha grossa colada na do grupo: relato do dono)
                bool barra = (a.D("impacto") ?? 0) >= 2;
                p.Children.Add(new Avalonia.Controls.Border { BorderBrush = cor, BorderThickness = new Avalonia.Thickness(barra ? 2 : 0, 0, 0, 0),
                    Child = Linha(a.S("titulo"), a.S("evidencia"), Etiqueta(g, cor), Detalhe.Botoes(a, Abre, "Início"), Icones.DaCategoria(Rotas.Categoria(a.S("categoria"), a.S("titulo"), a.S("comando")))) });
            }
            if (rx.D("total") is double tot && tot > 3)
                p.Children.Add(new Border { Padding = new Avalonia.Thickness(32, 12, 32, 16), BorderBrush = Tema.Linha, BorderThickness = new Avalonia.Thickness(0, 1, 0, 0),
                    Child = Botao($"Ver as outras {Num(tot - 3)} no Raio-x", false, () => Abre("raiox")).Com(b => b.HorizontalAlignment = HorizontalAlignment.Left) });
            lista = G(p);
        }
        jogosDesenhados = jogos?.ToJsonString();
        var secJogos = SecaoJogos(jogos);

        // "Última mudança" e "Enviar relatório" num grupo próprio, com título: sem ele pareciam parte da seção Jogos (pedido do dono)
        var um = d?["ultima_mudanca"];
        var atalhos = new StackPanel { Children = { Subtitulo("Atalhos", "Ctrl+K: digite o nome de uma tela para ir direto", "mais") } };
        if (um != null)
            atalhos.Children.Add(Linha("Última mudança", $"{Primeira(um.S("titulo"))}, {Quando(um.S("quando"))}: {Num(um.D("itens"))} itens", null,
                                       Botao("Desfazer", false, () => Abre("desfazer")), "desfazer"));
        Control? versao = Atualizacao.VersaoPronta is string v ? S(new Avalonia.Controls.Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Avalonia.Thickness(32, 18),
            Children = { new StackPanel { Spacing = 2, Children = { T($"Versão {v} pronta", null, Tema.Osso, 15).Com(t => t.FontWeight = Avalonia.Media.FontWeight.SemiBold), T("Já baixada. Reinicia em segundos e nada do que você fez se perde.", "rotulo") } },
                         Botao("Reiniciar agora", false, () =>
                         {
                             if (!Atualizacao.Aplica())
                                 Janela.Atual?.MostraCaixa(Janela.Caixa("Daqui a pouco", T("O Katharos está mudando algo no PC agora. A versão nova entra assim que terminar.", "sub"), Botao("Fechar", true, () => Janela.Atual!.FechaCaixa())), true);
                         }).Com(b => Avalonia.Controls.Grid.SetColumn(b, 1)) },
        }) : null;
        // achou um erro ou tem uma ideia: o relatório e o feedback a um clique, sempre à vista
        atalhos.Children.Add(Linha("Achou um erro ou tem uma ideia?", "Você vê tudo antes de sair.", null, Botao("Enviar relatório", false, () => Abre("enviar")), "enviar"));
        intelDesenhada = intel?.ToJsonString();
        var propostas = Inteligencia.ParaOInicio(intel ?? Servico.Guardado("sugestoes"), Abre, Recarrega);
        Monta(cab, versao, AvisoTarefas(), passo, numeros, lista, propostas, secJogos, G(atalhos));
    }

    /// <summary>Nada aplicado (pelo Katharos) nos últimos N dias.</summary>
    static bool NadaAplicado(JsonNode? ultima, int dias) =>
        ultima == null || !DateTime.TryParse(ultima.S("quando"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var q)
        || (DateTime.Now - q).TotalDays >= dias;

    Control PrimeirosPassos(bool notebook)
    {
        var p = new StackPanel { Margin = new Avalonia.Thickness(32, 26, 32, 22), Spacing = 4 };
        p.Children.Add(T("Primeiros passos", "rotulo"));
        p.Children.Add(T("Três passos, nesta ordem.", "forte", tamanho: 21));
        var passos = new (string titulo, string texto, string botao, string tela)[]
        {
            ("Faça o raio-x", "1 a 3 minutos. Só lê e dá a nota do PC.", "Fazer o raio-x", "raiox:rodar"),
            ("Otimize no modo seguro", "Marque o que quiser. Tudo volta pelo Desfazer.", "Abrir Otimizar", "otimizar"),
            ("Ligue a manutenção sozinha (opcional)", "O Katharos cuida do PC sozinho, uma vez por semana, quando você não está usando.", "Abrir Configurações", "config"),
        };
        for (int i = 0; i < passos.Length; i++)
        {
            var (ti, tx, bo, te) = passos[i];
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("44,*,Auto"), Margin = new Avalonia.Thickness(0, 14, 0, 0) };
            g.Children.Add(T((i + 1).ToString(), "numero", tamanho: 26));
            var meio = new StackPanel { Spacing = 2, Children = { T(ti, null, Tema.Osso, 16).Com(t => t.FontWeight = Avalonia.Media.FontWeight.SemiBold), T(tx, "rotulo", quebra: true).Com(t => { t.MaxWidth = 620; t.HorizontalAlignment = HorizontalAlignment.Left; }) } };
            Grid.SetColumn(meio, 1); g.Children.Add(meio);
            var b = Botao(bo, i == 0, () => Abre(te)); b.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(b, 2); g.Children.Add(b);
            p.Children.Add(g);
        }
        return G(p);
    }

    static Control Proximo(string titulo, string texto, params Control[] botoes) => Proximo(titulo, texto, null, botoes);

    static Control Proximo(string titulo, string texto, string? detalhes, params Control[] botoes)
    {
        var meio = new StackPanel { Spacing = 6, Children = { T("Próximo passo", "rotulo"), T(titulo, "forte", tamanho: 21, quebra: true) } };
        if (texto != "") meio.Children.Add(T(texto, "sub", quebra: true).Com(x => { x.MaxWidth = 640; x.HorizontalAlignment = HorizontalAlignment.Left; }));
        if (!string.IsNullOrWhiteSpace(detalhes)) meio.Children.Add(Detalhes(T(detalhes!, "rotulo", quebra: true).Com(x => { x.MaxWidth = 640; x.HorizontalAlignment = HorizontalAlignment.Left; })));
        var b = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        foreach (var x in botoes.Reverse()) b.Children.Add(x);
        return S(new Katharos.App.Controles.Fileira { Meio = meio, Direita = b, MinMeio = 380, Margin = new Avalonia.Thickness(32, 28) });
    }

    static string Primeira(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0]) + s[1..];

    /// <summary>Jogos, dentro do Início: as últimas sessões, o que limitou o jogo e o caminho para os detalhes.</summary>
    Control? SecaoJogos(JsonNode? j)
    {
        var ses = j.A("sessoes").OrderByDescending(x => x.S("inicio")).Take(3).ToList();
        if (ses.Count == 0) return null;
        var p = new StackPanel { Children = { Subtitulo("Jogos", null, "jogos") } };
        static string Limite(string x) => x switch { "gpu" => "placa de vídeo no limite", "cpu" => "processador no limite", "ram" => "memória cheia", "disco" => "disco", "" => "sem limite claro", _ => x };
        foreach (var x in ses)
        {
            string fps = x.D("fps_med") is double f ? $"{Num(f)} FPS médio" + (x.D("fps_1low") is double l ? $", {Num(l)} no 1% mais lento" : "") : "sem FPS medido";
            p.Children.Add(Linha($"{x.S("jogo")} · {Quando(x.S("inicio"))}", $"{Num(x.D("min"))} min · {fps} · o que limitou: {Limite(x.S("principal"))}"));
        }
        p.Children.Add(new Border { Padding = new Avalonia.Thickness(32, 12, 32, 16), BorderBrush = Tema.Linha, BorderThickness = new Avalonia.Thickness(0, 1, 0, 0),
            Child = Botao("Ver cada jogo e o antes e depois", false, () => Abre("jogos")).Com(b => b.HorizontalAlignment = HorizontalAlignment.Left) });
        return S(p);
    }
}
