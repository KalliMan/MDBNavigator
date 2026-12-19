import { LuChevronDown } from 'react-icons/lu';
import { ControlSize, fieldClass } from './controlStyles';

export interface SelectValue {
  text: string;
  value: string;
}

interface Props {
  id: string;
  value: string;
  values: SelectValue[];
  onChange: (value: string) => void;
  size?: ControlSize;
  // An accessible name for a select that has no visible <label for>.
  label?: string;
  disabled?: boolean;
  // The id of the paragraph that explains the choice (a hint under it).
  describedBy?: string;
}

export default function Select({ id, value, values, onChange, size = 'md', label, disabled, describedBy }: Props) {
  return (
    // A native select (keyboard, phones and screen readers know it) with our own chevron in place of the browser's.
    <div className="relative">
      <select id={id} value={value} onChange={e => onChange(e.target.value)} aria-label={label} aria-describedby={describedBy} disabled={disabled}
        className={`${fieldClass(size, false)} appearance-none pr-7`}>
        {values.map(v => <option value={v.value} key={v.value}>{v.text}</option>)}
      </select>
      <LuChevronDown size={14} aria-hidden="true"
        className="pointer-events-none absolute right-2 top-1/2 -translate-y-1/2 text-fg-muted" />
    </div>
  );
}
