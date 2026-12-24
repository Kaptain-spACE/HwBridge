<?php
declare(strict_types=1);

// Schickt eine Rückmeldung per Mail an uns. Gespeichert wird hier nichts außer den Zeitpunkten für die Mengenbremse.
const EMPFAENGER = 'hwbridge@hilpoltsteiner.eu';
const HOECHSTENS_JE_STUNDE = 20;

header("Content-Security-Policy: default-src 'none'; style-src 'self'; font-src 'self'; img-src 'self'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'");
header('Cache-Control: no-store');

function feld(string $name, int $laenge): string
{
    $wert = $_POST[$name] ?? '';
    return is_string($wert) && mb_check_encoding($wert, 'UTF-8') ? mb_substr(trim($wert), 0, $laenge) : '';
}

/** Bremst Massenversand. Bewusst ohne IP-Adressen, damit nichts über Besucher liegen bleibt. */
function nochPlatz(): bool
{
    $datei = @fopen(dirname(__DIR__, 2) . '/hwbridge-feedback-zeiten', 'c+');
    if ($datei === false || !flock($datei, LOCK_EX)) {
        return false;
    }
    $zeiten = array_filter(explode("\n", (string) stream_get_contents($datei)), fn($z) => (int) $z > time() - 3600);
    $frei = count($zeiten) < HOECHSTENS_JE_STUNDE;
    if ($frei) {
        $zeiten[] = (string) time();
    }
    ftruncate($datei, 0);
    rewind($datei);
    fwrite($datei, implode("\n", $zeiten));
    fclose($datei);
    return $frei;
}

$text = feld('text', 5000);
$pc = feld('pc', 300);
$mail = feld('mail', 200);
$fehler = '';

if ($_SERVER['REQUEST_METHOD'] === 'POST') {
    if (feld('homepage', 10) !== '') {
        // Das Feld ist für Menschen unsichtbar. Wer es ausfüllt, ist ein Programm und bekommt keinen Hinweis darauf.
        header('Location: feedback.php?danke', true, 303);
        exit;
    }
    if ($text === '') {
        $fehler = 'Schreib uns bitte kurz, was dir aufgefallen ist.';
    } elseif ($mail !== '' && !filter_var($mail, FILTER_VALIDATE_EMAIL)) {
        $fehler = 'Die Mailadresse stimmt so nicht. Du kannst das Feld auch leer lassen.';
    } elseif (!nochPlatz()) {
        $fehler = 'Gerade kommen zu viele Nachrichten an. Versuch es bitte später noch einmal oder schreib an ' . EMPFAENGER . '.';
    } else {
        $kopf = ['From' => 'HwBridge-Seite <' . EMPFAENGER . '>', 'Content-Type' => 'text/plain; charset=UTF-8', 'Content-Transfer-Encoding' => 'base64'];
        if ($mail !== '') {
            $kopf['Reply-To'] = $mail;
        }
        $inhalt = $text . "\n\n---\nPC: " . ($pc ?: 'nicht angegeben') . "\nAntwort an: " . ($mail ?: 'keine Adresse angegeben') . "\n";
        if (mail(EMPFAENGER, 'HwBridge Feedback', chunk_split(base64_encode($inhalt)), $kopf, '-f' . EMPFAENGER)) {
            header('Location: feedback.php?danke', true, 303);
            exit;
        }
        $fehler = 'Das Absenden hat nicht geklappt. Schreib uns bitte an ' . EMPFAENGER . '.';
    }
    http_response_code(422);
}
$h = fn(string $s): string => htmlspecialchars($s, ENT_QUOTES);
?>
<!DOCTYPE html>
<html lang="de">
<head>
<meta charset="utf-8">
<title>Feedback, HwBridge</title>
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="robots" content="noindex">
<link rel="icon" href="symbol.svg" type="image/svg+xml">
<link rel="stylesheet" href="stil.css">
</head>
<body>
<header><nav aria-label="Seite">
  <a class="marke" href="./"><svg viewBox="0 0 24 24" aria-hidden="true"><path fill="#fff" d="M6 0h2v4h3V0h2v4h3V0h2v4h2v2h4v2h-4v3h4v2h-4v3h4v2h-4v2h-2v4h-2v-4h-3v4h-2v-4H8v4H6v-4H4v-2H0v-2h4v-3H0v-2h4V8H0V6h4V4h2z"/><path fill="#0a5a3a" d="M8 8h8v8H8z"/></svg>HwBridge</a>
</nav></header>
<main class="band"><div class="text">
<?php if (isset($_GET['danke'])): ?>
<h1>Danke für dein Feedback</h1>
<p>Deine Nachricht ist bei uns angekommen.</p>
<p><a href="./">Zur Startseite</a></p>
<?php else: ?>
<h1>Gib uns Feedback</h1>
<p>Fehlen bei dir Werte oder stimmt etwas nicht? Beschreib kurz, was du siehst und was du erwartet hättest.</p>
<?php if ($fehler !== ''): ?><p class="fehler" role="alert"><?= $h($fehler) ?></p><?php endif ?>
<form method="post" action="feedback.php">
 <label for="text">Was ist dir aufgefallen?</label>
 <textarea id="text" name="text" rows="7" maxlength="5000" required><?= $h($text) ?></textarea>
 <label for="pc">Welcher PC? <span>Mainboard, Prozessor und Grafikkarte, wenn du sie kennst</span></label>
 <input id="pc" name="pc" maxlength="300" value="<?= $h($pc) ?>">
 <label for="mail">Deine Mailadresse <span>Nur, wenn du eine Antwort möchtest</span></label>
 <input id="mail" name="mail" type="email" maxlength="200" autocomplete="email" value="<?= $h($mail) ?>">
 <div class="falle" aria-hidden="true"><label for="homepage">Bitte leer lassen</label><input id="homepage" name="homepage" tabindex="-1" autocomplete="off"></div>
 <button type="submit">Feedback senden</button>
 <p class="leise">Die Nachricht kommt als Mail bei uns an. Mehr dazu unter <a href="impressum.html">Datenschutz</a>.</p>
</form>
<?php endif ?>
</div></main>
<footer><div><span>HwBridge von Florian Hilpoltsteiner</span><a href="./">Zur Startseite</a><a href="impressum.html">Impressum und Datenschutz</a></div></footer>
</body>
</html>
