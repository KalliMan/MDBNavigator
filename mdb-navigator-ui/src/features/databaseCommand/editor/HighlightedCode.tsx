import { Fragment, useEffect, useState } from 'react';
import useTheme from '../../../contexts/theme/useTheme';
import { highlightedLines, type TextPart } from './highlightedLines';
import { colourParts } from './monacoSetup';

interface Props {
  text: string;
  // The Monaco language, as SqlDialect.editorLanguage.
  language: string;
}

// Code in the query editor's colours, without an editor: for a <pre>. Until the colours are there, and when there are none, the plain text.
export default function HighlightedCode({ text, language }: Props) {
  const { theme } = useTheme();
  const [highlighted, setHighlighted] = useState<{ text: string; language: string; lines: TextPart[][] | null } | null>(null);

  useEffect(() => {
    let current = true;
    colourParts(text, language, theme)
      .then(parts => {
        if (current) {
          setHighlighted({ text, language, lines: highlightedLines(text, parts) });
        }
      })
      .catch(() => { /* the plain text stays */ });
    return () => { current = false; };
  }, [text, language, theme]);

  const lines = highlighted?.text === text && highlighted.language === language ? highlighted.lines : null;
  if (!lines) {
    return text;
  }
  return lines.map((parts, i) => (
    // The lines and parts of one text never change places.
    <Fragment key={i}>
      {i > 0 && '\n'}
      {parts.map((part, j) => <span key={j} className={part.className}>{part.text}</span>)}
    </Fragment>
  ));
}
