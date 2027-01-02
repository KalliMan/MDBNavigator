// A text of databases.ts, with what stands between backticks shown as code. Every second part is such a piece.
export default function TextWithCode({ text }: { text: string }) {
  return (
    <>
      {text.split('`').map((part, index) => index % 2 === 0
        ? part
        : <code key={index} className="font-mono text-[0.93em]">{part}</code>)}
    </>
  );
}
