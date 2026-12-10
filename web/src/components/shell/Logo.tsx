export function Logo({ size = 26 }: { size?: number }) {
  return (
    <svg width={size} height={size} viewBox="0 0 32 32" aria-hidden>
      <defs>
        <linearGradient id="logo-stroke" x1="0" y1="1" x2="1" y2="0">
          <stop offset="0" stopColor="#C8173B" />
          <stop offset="1" stopColor="#F2557F" />
        </linearGradient>
      </defs>
      <rect width="32" height="32" rx="8" fill="#1B161A" stroke="#372D33" />
      <path d="M7 22 L13 9 L19 18 L25 10" fill="none" stroke="url(#logo-stroke)" strokeWidth="2.6" strokeLinecap="round" strokeLinejoin="round" />
      <circle cx="25" cy="10" r="2.6" fill="#B5E33B" />
    </svg>
  )
}
