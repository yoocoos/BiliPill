package com.yoocoos.bilipill

import android.app.Application
import com.yoocoos.bilipill.service.PlayerController

class BiliPillApp : Application() {
    lateinit var controller: PlayerController
        private set

    override fun onCreate() {
        super.onCreate()
        instance = this
        controller = PlayerController(this)
    }

    companion object {
        lateinit var instance: BiliPillApp
            private set
    }
}
