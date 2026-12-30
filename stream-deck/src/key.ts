export const disconnectedNotice = "Open Mirror Wall and turn on Settings › Wall & Stage › Stream Deck.";

export type InspectorChoice = { label: string; value: string; disabled?: boolean };
export type InspectorChoices = { event: string; items: InspectorChoice[]; notice: string };

const maxLines = 3;
const lineWidth = 11;
const graphemes = new Intl.Segmenter(undefined, { granularity: "grapheme" });
const wide = /[\p{Extended_Pictographic}\p{Regional_Indicator}\p{Script=Han}\p{Script=Hiragana}\p{Script=Katakana}\p{Script=Hangul}]/u;

function width(character: string): number {
  return wide.test(character) ? 2 : 1;
}

export function wrapTitle(title: string): string {
  const lines: string[][] = [[]];
  let line = lines[0];
  let used = 0;

  for (const word of title.trim().split(/\s+/u)) {
    const letters = [...graphemes.segment(word)].map(({ segment }) => segment);
    const wordWidth = letters.reduce((sum, character) => sum + width(character), 0);
    if (used && used + 1 + wordWidth <= lineWidth) {
      line.push(" ");
      used++;
    } else if (used) {
      line = [];
      lines.push(line);
      used = 0;
    }

    for (const character of letters) {
      if (used + width(character) > lineWidth) {
        line = [];
        lines.push(line);
        used = 0;
      }
      if (lines.length > maxLines) {
        const last = lines[maxLines - 1];
        while (last.reduce((sum, letter) => sum + width(letter), 0) >= lineWidth) last.pop();
        last.push("…");
        return lines.slice(0, maxLines).map((letters) => letters.join("")).join("\n");
      }
      line.push(character);
      used += width(character);
    }
  }
  return lines.map((letters) => letters.join("")).join("\n");
}
