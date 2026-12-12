interface Props {
  icon: React.ReactNode;
  label: string;
  // The tooltip; the label when left out.
  title?: string;
  onClick: () => void;
}

// A quiet button in the top bar, for a workspace tool (history, saved queries).
export default function TopBarButton({ icon, label, title, onClick }: Props) {
  return (
    <button
      type="button"
      title={title ?? label}
      onClick={onClick}
      className="flex h-7 items-center gap-1.5 rounded-[3px] px-2 text-fg-muted hover:bg-hover hover:text-fg cursor-pointer"
    >
      {icon}
      <span>{label}</span>
    </button>
  );
}
