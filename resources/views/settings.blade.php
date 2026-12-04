<!DOCTYPE html>
<html lang="en">
<head>
    <meta charset="UTF-8">
    <meta name="viewport" content="width=device-width, initial-scale=1.0">
    <title>Account Settings</title>
    <link rel="stylesheet" href="{{ asset('css/fonts.css') }}">
    <script src="{{ asset('js/tailwindcss.js') }}"></script>
</head>
<body class="bg-[#F8FAFC] text-slate-800 flex items-center justify-center min-h-screen relative p-4 md:p-8">

    <div class="w-full max-w-4xl grid grid-cols-1 lg:grid-cols-2 gap-6 items-start">
        <div class="bg-white p-8 rounded-3xl shadow-lg border border-slate-100 w-full">
        
        <!-- Top Navigation Actions -->
        <div class="mb-6 flex justify-between items-center">
            <a href="{{ route('fleet') }}" class="inline-flex items-center gap-1.5 text-xs font-bold text-slate-400 hover:text-indigo-500 transition-colors">
                <svg class="w-4 h-4" fill="none" stroke="currentColor" viewBox="0 0 24 24"><path stroke-linecap="round" stroke-linejoin="round" stroke-width="2" d="M10 19l-7-7m0 0l7-7m7 7h18"></path></svg>
                Back to Dashboard
            </a>
            
            <!-- New SFTP Button -->
            <a href="{{ route('secure.test') }}" class="inline-flex items-center gap-1.5 text-xs font-bold text-indigo-600 hover:text-indigo-700 bg-indigo-50 hover:bg-indigo-100 px-3 py-1.5 rounded-lg transition-colors border border-indigo-100 shadow-sm">
                <svg class="w-4 h-4" fill="none" stroke="currentColor" viewBox="0 0 24 24"><path stroke-linecap="round" stroke-linejoin="round" stroke-width="2" d="M5 8h14M5 8a2 2 0 110-4h14a2 2 0 110 4M5 8v10a2 2 0 002 2h10a2 2 0 002-2V8m-9 4h4"></path></svg>
                SFTP Explorer
            </a>
        </div>

        <div class="mb-8">
            <h1 class="text-2xl font-extrabold text-slate-900 tracking-tight">Account <span class="text-indigo-500">Settings</span></h1>
            <p class="text-slate-500 text-sm mt-1">Change the password for <strong class="text-slate-700 uppercase">{{ auth()->user()->name }}</strong>.</p>
        </div>

        <!-- Success Message -->
        @if(session('success'))
            <div class="mb-5 bg-emerald-50 border border-emerald-100 text-emerald-600 px-4 py-3 rounded-xl text-sm font-bold flex items-center gap-2">
                <svg class="w-5 h-5 shrink-0" fill="none" stroke="currentColor" viewBox="0 0 24 24"><path stroke-linecap="round" stroke-linejoin="round" stroke-width="2" d="M9 12l2 2 4-4m6 2a9 9 0 11-18 0 9 9 0 0118 0z"></path></svg>
                {{ session('success') }}
            </div>
        @endif

        <form method="POST" action="{{ route('settings.password') }}" class="space-y-4">
            @csrf
            
            <div>
                <label class="block text-xs font-bold text-slate-700 mb-1">Current Password</label>
                <input type="password" name="current_password" required class="w-full px-4 py-2.5 rounded-xl bg-slate-50 border border-slate-200 focus:border-indigo-500 focus:ring-2 focus:ring-indigo-200 outline-none transition-all text-sm" placeholder="••••••••">
                @error('current_password')
                    <p class="text-rose-500 text-xs font-bold mt-1">{{ $message }}</p>
                @enderror
            </div>

            <div class="pt-2 border-t border-slate-100">
                <label class="block text-xs font-bold text-slate-700 mb-1">New Password <span class="text-slate-400 font-normal">(Min. 8 characters)</span></label>
                <input type="password" name="new_password" required class="w-full px-4 py-2.5 rounded-xl bg-slate-50 border border-slate-200 focus:border-indigo-500 focus:ring-2 focus:ring-indigo-200 outline-none transition-all text-sm" placeholder="••••••••">
                @error('new_password')
                    <p class="text-rose-500 text-xs font-bold mt-1">{{ $message }}</p>
                @enderror
            </div>

            <div>
                <label class="block text-xs font-bold text-slate-700 mb-1">Confirm New Password</label>
                <input type="password" name="new_password_confirmation" required class="w-full px-4 py-2.5 rounded-xl bg-slate-50 border border-slate-200 focus:border-indigo-500 focus:ring-2 focus:ring-indigo-200 outline-none transition-all text-sm" placeholder="••••••••">
            </div>

            <button type="submit" class="w-full bg-slate-900 hover:bg-black text-white font-bold py-3 rounded-xl transition-colors shadow-lg mt-4">
                Update Password
            </button>
        </form>
        </div>

        <!-- Edge Agent Fleet Updates Card -->
        <div class="bg-white p-8 rounded-3xl shadow-lg border border-slate-100 w-full">
            <div class="mb-6">
                <div class="flex items-center justify-between gap-2">
                    <h2 class="text-xl font-extrabold text-slate-900 tracking-tight">Edge Agent <span class="text-indigo-500">Updates</span></h2>
                    <span class="px-2.5 py-0.5 rounded-full text-xs font-mono font-bold bg-indigo-50 text-indigo-700 border border-indigo-200">
                        Latest: v{{ $agentManifest['version'] ?? config('app.version') }}
                    </span>
                </div>
                <p class="text-slate-500 text-xs mt-1">
                    Air-gapped self-update distribution for <code class="font-mono text-slate-700">NGCTelemetryAgent.exe</code>.
                </p>
            </div>

            <!-- Global Fleet Force Update -->
            <div class="p-4 rounded-2xl border {{ ($globalPolicy?->force_update ?? false) ? 'border-amber-200 bg-amber-50/60' : 'border-slate-200 bg-slate-50/70' }} mb-5">
                <div class="flex items-center justify-between mb-2">
                    <div>
                        <span class="text-xs font-extrabold text-slate-800 uppercase tracking-wider">Global Fleet (All Plants)</span>
                        @if($globalPolicy?->force_update ?? false)
                            <p class="text-[11px] font-semibold text-amber-700 mt-0.5">
                                Active force-update policy (v{{ $globalPolicy->target_version }}, Nonce: <span class="font-mono">{{ $globalPolicy->force_nonce }}</span>)
                            </p>
                        @else
                            <p class="text-[11px] text-slate-500 mt-0.5">No global force-update active.</p>
                        @endif
                    </div>
                </div>
                <div class="flex items-center gap-2 mt-3">
                    <form method="POST" action="{{ route('agent.force-update') }}" class="flex-1">
                        @csrf
                        <input type="hidden" name="scope" value="global">
                        <button type="submit" class="w-full bg-indigo-600 hover:bg-indigo-700 text-white text-xs font-bold py-2.5 px-3 rounded-xl transition-colors shadow-sm">
                            Force Update All Plants
                        </button>
                    </form>
                    @if($globalPolicy?->force_update ?? false)
                        <form method="POST" action="{{ route('agent.cancel-force-update') }}">
                            @csrf
                            <input type="hidden" name="scope" value="global">
                            <button type="submit" class="bg-white hover:bg-rose-50 text-rose-600 border border-rose-200 text-xs font-bold py-2.5 px-3 rounded-xl transition-colors">
                                Cancel
                            </button>
                        </form>
                    @endif
                </div>
            </div>

            <!-- Per-Plant Force Update -->
            <div>
                <span class="block text-xs font-bold text-slate-700 mb-2">Per-Plant Force Update</span>
                <div class="space-y-2">
                    @foreach($allPlants as $pId => $pInfo)
                        @php $pPolicy = $plantPolicies->get((string)$pId); @endphp
                        <div class="flex items-center justify-between gap-2 p-2.5 rounded-xl border {{ $pPolicy ? 'border-amber-200 bg-amber-50/50' : 'border-slate-100 bg-slate-50' }}">
                            <div>
                                <span class="text-xs font-bold text-slate-800">{{ $pInfo['name'] }}</span>
                                @if($pPolicy)
                                    <span class="ml-1.5 text-[10px] font-mono font-bold text-amber-700 bg-amber-100 px-1.5 py-0.5 rounded">
                                        FORCED ({{ $pPolicy->force_nonce }})
                                    </span>
                                @endif
                            </div>
                            <div class="flex items-center gap-1.5">
                                <form method="POST" action="{{ route('agent.force-update') }}">
                                    @csrf
                                    <input type="hidden" name="scope" value="plant">
                                    <input type="hidden" name="plant" value="{{ $pId }}">
                                    <button type="submit" class="bg-slate-900 hover:bg-indigo-600 text-white text-[11px] font-bold px-2.5 py-1.5 rounded-lg transition-colors">
                                        Force Update
                                    </button>
                                </form>
                                @if($pPolicy)
                                    <form method="POST" action="{{ route('agent.cancel-force-update') }}">
                                        @csrf
                                        <input type="hidden" name="scope" value="plant">
                                        <input type="hidden" name="plant" value="{{ $pId }}">
                                        <button type="submit" class="bg-white hover:bg-rose-50 text-rose-600 border border-rose-200 text-[11px] font-bold px-2 py-1.5 rounded-lg transition-colors">
                                            Cancel
                                        </button>
                                    </form>
                                @endif
                            </div>
                        </div>
                    @endforeach
                </div>
            </div>

            <!-- Legacy Line Rollout (Auto-Update-Runner Pull Migration) -->
            <div class="mt-6 pt-5 border-t border-slate-100">
                <div class="flex items-center justify-between gap-2 mb-2">
                    <div>
                        <span class="block text-xs font-extrabold text-slate-800 uppercase tracking-wider">Legacy Line Migration (Auto-Update-Runner)</span>
                        <p class="text-[11px] text-slate-500">Controls <code class="font-mono">agent-rollout.json</code> to auto-migrate lines still running <code class="font-mono">Push-Telemetry.ps1</code>.</p>
                    </div>
                    <span class="px-2 py-0.5 rounded-full text-[10px] font-bold {{ ($rolloutConfig['enabled'] ?? false) ? 'bg-emerald-50 text-emerald-700 border border-emerald-200' : 'bg-slate-100 text-slate-600 border border-slate-200' }}">
                        {{ ($rolloutConfig['enabled'] ?? false) ? 'ACTIVE' : 'PAUSED' }}
                    </span>
                </div>

                <form method="POST" action="{{ route('agent.rollout') }}" class="space-y-3 mt-3 p-4 rounded-2xl border border-slate-200 bg-slate-50/70">
                    @csrf
                    <div class="flex items-center justify-between gap-3">
                        <label class="inline-flex items-center gap-2 text-xs font-bold text-slate-700 cursor-pointer">
                            <input type="checkbox" name="enabled" value="1" {{ ($rolloutConfig['enabled'] ?? false) ? 'checked' : '' }} class="rounded border-slate-300 text-indigo-600 focus:ring-indigo-500">
                            Enable Auto-Migration Signal
                        </label>
                        <select name="mode" class="text-xs font-bold text-slate-700 bg-white border border-slate-200 rounded-lg px-2.5 py-1.5 outline-none focus:border-indigo-500">
                            <option value="allowlist" {{ ($rolloutConfig['mode'] ?? 'allowlist') === 'allowlist' ? 'selected' : '' }}>Allowlist (Selected Lines/Plants)</option>
                            <option value="all" {{ ($rolloutConfig['mode'] ?? '') === 'all' ? 'selected' : '' }}>All Lines (Full Fleet)</option>
                        </select>
                    </div>

                    <div class="grid grid-cols-2 gap-2.5">
                        <div>
                            <label class="block text-[10px] font-bold text-slate-500 uppercase mb-1">Plants (comma-separated)</label>
                            <input type="text" name="plants" value="{{ implode(', ', $rolloutConfig['plants'] ?? []) }}" placeholder="e.g. 9" class="w-full px-3 py-1.5 rounded-lg bg-white border border-slate-200 text-xs font-mono outline-none focus:border-indigo-500">
                        </div>
                        <div>
                            <label class="block text-[10px] font-bold text-slate-500 uppercase mb-1">Lines (comma-separated)</label>
                            <input type="text" name="lines" value="{{ implode(', ', $rolloutConfig['lines'] ?? []) }}" placeholder="e.g. 93, 94" class="w-full px-3 py-1.5 rounded-lg bg-white border border-slate-200 text-xs font-mono outline-none focus:border-indigo-500">
                        </div>
                    </div>

                    <div class="grid grid-cols-2 gap-2.5">
                        <div>
                            <label class="block text-[10px] font-bold text-slate-500 uppercase mb-1">Nodes (Plant-Line-Side)</label>
                            <input type="text" name="nodes" value="{{ implode(', ', $rolloutConfig['nodes'] ?? []) }}" placeholder="e.g. 9-93-L" class="w-full px-3 py-1.5 rounded-lg bg-white border border-slate-200 text-xs font-mono outline-none focus:border-indigo-500">
                        </div>
                        <div>
                            <label class="block text-[10px] font-bold text-slate-500 uppercase mb-1">IPs (optional)</label>
                            <input type="text" name="ips" value="{{ implode(', ', $rolloutConfig['ips'] ?? []) }}" placeholder="e.g. 172.16.199.8" class="w-full px-3 py-1.5 rounded-lg bg-white border border-slate-200 text-xs font-mono outline-none focus:border-indigo-500">
                        </div>
                    </div>

                    <button type="submit" class="w-full bg-indigo-600 hover:bg-indigo-700 text-white text-xs font-bold py-2 px-3 rounded-xl transition-colors shadow-sm">
                        Save Rollout Signal
                    </button>
                </form>
            </div>
        </div>
    </div>

</body>
</html>