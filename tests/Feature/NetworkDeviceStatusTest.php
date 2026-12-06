<?php

use App\Models\TelemetryLog;
use Illuminate\Foundation\Testing\RefreshDatabase;
use Illuminate\Support\Facades\Cache;

uses(RefreshDatabase::class);

test('store endpoint persists Network_Devices JSON and populates plant_matrix cache', function () {
    Cache::flush();

    $devices = [
        ['Interface' => 'Eth1 (10gtek)', 'Group' => 'PRE', 'Name' => 'PRE_TOP', 'Ip' => '10.10.1.21', 'Online' => true],
        ['Interface' => 'Eth4 (Alias)', 'Group' => 'Alias', 'Name' => 'ID_reader', 'Ip' => '192.168.200.10', 'Online' => true],
        ['Interface' => 'Eth4 (Alias)', 'Group' => 'Peer PC', 'Name' => 'Right_PC', 'Ip' => '192.168.200.2', 'Online' => false],
        ['Interface' => 'Eth3', 'Group' => 'IO', 'Name' => 'IO_Top', 'Ip' => '10.10.4.10', 'Online' => true],
    ];

    $response = $this->postJson('/api/system-status', [
        'Plant' => '9',
        'Line' => '93',
        'Tier 1' => 'LT',
        'Tier 2' => 'LB',
        'IpAddress' => '172.16.199.3',
        'Network_Devices' => $devices,
    ]);

    $response->assertStatus(200);

    $log = TelemetryLog::latest()->first();
    expect($log)->not->toBeNull()
        ->and($log->network_devices)->toBeArray()
        ->and($log->network_devices)->toHaveCount(4)
        ->and($log->network_devices[2]['Name'])->toBe('Right_PC')
        ->and($log->network_devices[2]['Online'])->toBeFalse();

    $matrix = Cache::get('plant_matrix', []);
    expect($matrix['9-93-L']['Network_Devices'] ?? null)->toHaveCount(4);
});

test('legacy payload without Network_Devices succeeds and renders neutral badge on node page', function () {
    Cache::flush();

    $response = $this->postJson('/api/system-status', [
        'Plant' => '9',
        'Line' => '94',
        'Tier 1' => 'RT',
        'Tier 2' => 'RB',
        'IpAddress' => '172.16.199.4',
    ]);

    $response->assertStatus(200);

    $log = TelemetryLog::latest()->first();
    expect($log->network_devices)->toBeNull();

    $this->get('/node/9/94/R')
        ->assertStatus(200)
        ->assertSee('Devices: -');
});

test('node view renders header badge, modal snapshots, and Recent History Devices column with cache fallback', function () {
    Cache::flush();

    $devices = [
        ['Interface' => 'Eth1 (10gtek)', 'Group' => 'PRE', 'Name' => 'PRE_TOP', 'Ip' => '10.10.1.21', 'Online' => true],
        ['Interface' => 'Eth4 (Alias)', 'Group' => 'Peer PC', 'Name' => 'Right_PC', 'Ip' => '192.168.200.2', 'Online' => false],
        ['Interface' => 'Eth3', 'Group' => 'IO', 'Name' => 'IO_Top', 'Ip' => '10.10.4.10', 'Online' => true],
    ];

    $log = TelemetryLog::create([
        'plant' => '9',
        'line' => '95',
        'side' => 'L',
        'tier_1' => 'LT',
        'tier_2' => 'LB',
        'ip_address' => '172.16.199.5',
        'network_devices' => $devices,
    ]);

    // Cache is empty -> verify DB fallback restores Network_Devices
    $this->get('/node/9/95/L')
        ->assertStatus(200)
        ->assertSee('Devices: 2/3')
        ->assertSee('2/3')
        ->assertSee("openNetworkDevicesModal('latest')", false)
        ->assertSee("openNetworkDevicesModal('log-{$log->id}')", false)
        ->assertSee('Right_PC')
        ->assertSee('192.168.200.2');
});
