<?php

namespace App\Models;

use Illuminate\Database\Eloquent\Model;

class AgentUpdatePolicy extends Model
{
    protected $fillable = [
        'scope',
        'plant',
        'line',
        'side',
        'target_version',
        'force_update',
        'force_nonce',
        'triggered_by',
        'triggered_at',
    ];

    protected $casts = [
        'force_update' => 'boolean',
        'triggered_at' => 'datetime',
    ];
}
